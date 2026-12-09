#!/usr/bin/env python3
"""A local OAuth 2.0 authorization server for testing T-Rex's own client. Standard library only.

LIMIT, stated plainly: this proves OUR client (authorization URL, PKCE, loopback redirect, code exchange, token storage, refresh). It does
not prove a third-party provider's behaviour or quirks. A real provider remains the last mile and is an open item.

It is a real HTTPS server on 127.0.0.1 with a self-signed certificate made at start. It is strict on purpose: a stub that only says
yes is a mirror. It refuses a wrong client secret, an expired code, a replayed code, a redirect URI that differs from the one the code
was issued for, a wrong PKCE verifier, and a replayed or wrong refresh token. Each refusal is the standard OAuth error body.

  python3 oauth_stub_provider.py [--mode MODE] [--client-id ID] [--client-secret SECRET]
Modes (one fault per process; the default is a well-behaved provider):
  normal               everything works, refresh tokens rotate
  expired-code         every code is already expired when it is exchanged
  burn-code            the consent step redeems the code itself first, so the client's exchange is a replay
  redirect-mismatch    the token endpoint believes the code was issued for a different redirect URI
  authorize-rejects-redirect   the authorization endpoint refuses the redirect URI with a 400 page, as a provider does for an unregistered one
Prints one JSON line on stdout when ready: {"port": N, "thumbprint": "<sha256 of the certificate, hex>"}.
GET /_state returns what the stub saw, so a test can assert that a refused exchange never produced a token.
"""
import argparse, base64, hashlib, html, json, os, secrets, ssl, subprocess, sys, tempfile, threading, time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlencode, urlparse

ARGS = None
LOCK = threading.RLock()
CODES = {}      # code -> dict(redirect, challenge, client_id, issued, used, scope)
REFRESH = {}    # refresh token -> dict(client_id, scope, used)
STATE = {"authorize_requests": 0, "approvals": 0, "token_requests": 0, "tokens_issued": 0, "refusals": [], "last_authorize": {}}


def b64url(raw):
    return base64.urlsafe_b64encode(raw).rstrip(b"=").decode()


def refuse(handler, status, error, description):
    with LOCK:
        STATE["refusals"].append(error + ": " + description)
    handler.send_json(status, {"error": error, "error_description": description})


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, *a):
        pass

    def send_json(self, status, body):
        data = json.dumps(body).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(data)

    def send_page(self, status, text):
        data = text.encode()
        self.send_response(status)
        self.send_header("Content-Type", "text/html; charset=utf-8")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self):
        url = urlparse(self.path)
        q = {k: v[0] for k, v in parse_qs(url.query).items()}
        if url.path == "/_state":
            with LOCK:
                return self.send_json(200, STATE)
        if url.path == "/authorize":
            return self.authorize(q)
        if url.path == "/authorize/approve":
            return self.approve(q)
        self.send_page(404, "not found")

    def authorize(self, q):
        with LOCK:
            STATE["authorize_requests"] += 1
            STATE["last_authorize"] = q
        problems = []
        if q.get("response_type") != "code": problems.append("response_type must be code")
        if q.get("client_id") != ARGS.client_id: problems.append("unknown client_id")
        if q.get("code_challenge_method") != "S256": problems.append("code_challenge_method must be S256")
        if not q.get("code_challenge"): problems.append("code_challenge is missing")
        if not q.get("state"): problems.append("state is missing")
        if not q.get("resource"): problems.append("resource is missing")
        redirect = q.get("redirect_uri", "")
        ru = urlparse(redirect)
        if ru.scheme != "http" or ru.hostname != "127.0.0.1" or not ru.port or ru.path != "/callback":
            problems.append("redirect_uri must be http://127.0.0.1:<port>/callback")
        if ARGS.mode == "authorize-rejects-redirect":
            problems = ["redirect_uri is not registered for this client"]
        if problems:
            with LOCK:
                STATE["refusals"].append("authorize: " + "; ".join(problems))
            return self.send_page(400, "<h1>Authorization refused</h1><p>" + html.escape("; ".join(problems)) + "</p>")
        approve = "/authorize/approve?" + urlencode(q)
        self.send_page(200, "<!doctype html><title>Stub consent</title><h1>Stub provider: allow T-Rex?</h1>"
                            "<p>Local test provider. No real account is involved.</p>"
                            '<a id="allow" href="' + html.escape(approve) + '">Allow</a>')

    def approve(self, q):
        code = secrets.token_urlsafe(24)
        with LOCK:
            STATE["approvals"] += 1
            CODES[code] = {"redirect": q["redirect_uri"], "challenge": q["code_challenge"], "client_id": q["client_id"],
                           "issued": time.time(), "used": False, "scope": q.get("scope", "")}
            if ARGS.mode == "burn-code":
                CODES[code]["used"] = True   # someone redeemed it first: the client's exchange is a replay
        location = q["redirect_uri"] + "?" + urlencode({"code": code, "state": q["state"]})
        self.send_response(302)
        self.send_header("Location", location)
        self.send_header("Content-Length", "0")
        self.end_headers()

    def do_POST(self):
        url = urlparse(self.path)
        length = int(self.headers.get("Content-Length", "0"))
        form = {k: v[0] for k, v in parse_qs(self.rfile.read(length).decode()).items()}
        if url.path != "/token":
            return self.send_page(404, "not found")
        with LOCK:
            STATE["token_requests"] += 1
        if form.get("client_id") != ARGS.client_id:
            return refuse(self, 401, "invalid_client", "unknown client_id")
        if not secrets.compare_digest(form.get("client_secret", ""), ARGS.client_secret):
            return refuse(self, 401, "invalid_client", "client authentication failed")
        grant = form.get("grant_type")
        if grant == "authorization_code":
            return self.exchange(form)
        if grant == "refresh_token":
            return self.refresh(form)
        refuse(self, 400, "unsupported_grant_type", "unsupported grant_type")

    def exchange(self, form):
        with LOCK:
            entry = CODES.get(form.get("code", ""))
            if entry is None:
                return refuse(self, 400, "invalid_grant", "unknown code")
            if entry["used"]:
                return refuse(self, 400, "invalid_grant", "code already used")
            entry["used"] = True   # single use, even when the rest of the request is wrong
            expired = ARGS.mode == "expired-code" or time.time() - entry["issued"] > 60
            expected_redirect = "http://127.0.0.1:1/other" if ARGS.mode == "redirect-mismatch" else entry["redirect"]
        if expired:
            return refuse(self, 400, "invalid_grant", "code expired")
        if form.get("redirect_uri") != expected_redirect:
            return refuse(self, 400, "invalid_grant", "redirect_uri does not match the one the code was issued for")
        verifier = form.get("code_verifier", "")
        if not (43 <= len(verifier) <= 128) or b64url(hashlib.sha256(verifier.encode()).digest()) != entry["challenge"]:
            return refuse(self, 400, "invalid_grant", "code_verifier does not match the code_challenge")
        self.issue(entry["scope"])

    def refresh(self, form):
        with LOCK:
            entry = REFRESH.get(form.get("refresh_token", ""))
            if entry is None:
                return refuse(self, 400, "invalid_grant", "unknown refresh token")
            if entry["used"]:
                return refuse(self, 400, "invalid_grant", "refresh token already used")
            entry["used"] = True   # rotation: each refresh token works once
            scope = entry["scope"]
        self.issue(scope)

    def issue(self, scope):
        access = "at-" + secrets.token_urlsafe(18)
        refresh = "rt-" + secrets.token_urlsafe(18)
        with LOCK:
            REFRESH[refresh] = {"scope": scope, "used": False}
            STATE["tokens_issued"] += 1
        self.send_json(200, {"access_token": access, "token_type": "Bearer", "expires_in": 3600, "refresh_token": refresh, "scope": scope})


def main():
    global ARGS
    p = argparse.ArgumentParser()
    p.add_argument("--mode", default="normal", choices=["normal", "expired-code", "burn-code", "redirect-mismatch", "authorize-rejects-redirect"])
    p.add_argument("--client-id", default="trex-test-client")
    p.add_argument("--client-secret", default="correct-horse-battery")
    ARGS = p.parse_args()
    folder = tempfile.mkdtemp(prefix="trex-oauth-stub-")
    cert, key = os.path.join(folder, "cert.pem"), os.path.join(folder, "key.pem")
    subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-keyout", key, "-out", cert, "-days", "1",
                    "-subj", "/CN=127.0.0.1", "-addext", "subjectAltName=IP:127.0.0.1"], check=True, capture_output=True)
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    context.load_cert_chain(cert, key)
    server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
    server.socket = context.wrap_socket(server.socket, server_side=True)
    thumb = hashlib.sha256(ssl.PEM_cert_to_DER_cert(open(cert).read())).hexdigest()
    print(json.dumps({"port": server.server_address[1], "thumbprint": thumb}), flush=True)
    server.serve_forever()


if __name__ == "__main__":
    main()
