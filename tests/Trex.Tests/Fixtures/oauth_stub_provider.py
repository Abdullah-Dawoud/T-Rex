#!/usr/bin/env python3
"""A local OAuth 2.0 authorization server for testing T-Rex's own client. Standard library only.

LIMIT, stated plainly: this proves OUR client (discovery, client registration, authorization URL, PKCE, loopback redirect, code exchange,
token storage, refresh). It does not prove a third-party provider's behaviour or quirks. A real provider remains the last mile and is an
open item.

It is a real HTTPS server on 127.0.0.1 with a self-signed certificate made at start. It is strict on purpose: a stub that only says
yes is a mirror. It refuses a wrong client secret, an expired code, a replayed code, a redirect URI that differs from the one the code
was issued for, a wrong PKCE verifier, a replayed or wrong refresh token, and a registration request that is missing its name, its
loopback redirect address, or a client authentication method it does not support. Each refusal is the standard OAuth error body.

It also behaves like a hosted MCP server that advertises itself: POST /mcp answers 401 with a WWW-Authenticate naming its
protected-resource metadata, and the well-known documents name the authorization, token and registration endpoints.

  python3 oauth_stub_provider.py [--mode MODE] [--client-id ID] [--client-secret SECRET]
Modes (one fault per process; the default is a well-behaved provider):
  normal               everything works, refresh tokens rotate
  no-registration      the metadata advertises no registration endpoint and /register is not there, so a client id has to be pasted
  expired-code         every code is already expired when it is exchanged
  burn-code            the consent step redeems the code itself first, so the client's exchange is a replay
  redirect-mismatch    the token endpoint believes the code was issued for a different redirect URI
  authorize-rejects-redirect   the authorization endpoint refuses the redirect URI with a 400 page, as a provider does for an unregistered one
Prints one JSON line on stdout when ready: {"port": N, "thumbprint": "<sha256 of the certificate, hex>"}.
GET /_state returns what the stub saw, so a test can assert that a refused exchange never produced a token.
"""
import argparse, base64, hashlib, html, json, os, secrets, socketserver, ssl, subprocess, sys, tempfile, threading, time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlencode, urlparse

ARGS = None
LOCK = threading.RLock()
CODES = {}      # code -> dict(redirect, challenge, client_id, issued, used, scope)
REFRESH = {}    # refresh token -> dict(client_id, scope, used)
REGISTERED = {} # client_id -> dict(secret, method, redirects)
STATE = {"authorize_requests": 0, "approvals": 0, "token_requests": 0, "tokens_issued": 0, "registrations": 0,
         "refusals": [], "last_authorize": {}, "last_registration": {}}

LOOPBACK = "http://127.0.0.1"


def b64url(raw):
    return base64.urlsafe_b64encode(raw).rstrip(b"=").decode()


def refuse(handler, status, error, description):
    with LOCK:
        STATE["refusals"].append(error + ": " + description)
    handler.send_json(status, {"error": error, "error_description": description})


def is_loopback_callback(value):
    try:
        parsed = urlparse(value)
        return parsed.scheme == "http" and parsed.hostname == "127.0.0.1" and bool(parsed.port) and parsed.path == "/callback"
    except ValueError:
        return False


class LoopbackServer(ThreadingHTTPServer):
    """The stub's own HTTP server, bound without the reverse-DNS lookup.

    http.server.HTTPServer.server_bind() calls socket.getfqdn() on the bind address only to fill
    server_name, which this server never reads. On a machine whose resolver does not answer for
    127.0.0.1 that call waits out the resolver's own timeouts before the port is known and the
    ready line is printed, so a caller waiting for the line sees a live, silent process for as
    long as it is willing to wait. The name and port are taken straight from the socket instead.
    """

    def server_bind(self):
        socketserver.TCPServer.server_bind(self)
        host, port = self.server_address[:2]
        self.server_name = str(host)
        self.server_port = port


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, *a):
        pass

    def send_json(self, status, body, headers=None):
        data = json.dumps(body).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", "no-store")
        for name, value in (headers or {}).items():
            self.send_header(name, value)
        self.end_headers()
        self.wfile.write(data)

    def send_page(self, status, text):
        data = text.encode()
        self.send_response(status)
        self.send_header("Content-Type", "text/html; charset=utf-8")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    @property
    def base(self):
        return "https://127.0.0.1:" + str(self.server.server_address[1])

    def do_GET(self):
        url = urlparse(self.path)
        q = {k: v[0] for k, v in parse_qs(url.query).items()}
        if url.path == "/_state":
            with LOCK:
                return self.send_json(200, STATE)
        if url.path == "/.well-known/oauth-protected-resource":
            return self.send_json(200, {"resource": self.base, "authorization_servers": [self.base],
                                        "scopes_supported": ["read", "write"], "bearer_methods_supported": ["header"]})
        if url.path == "/.well-known/oauth-authorization-server":
            return self.send_json(200, self.metadata())
        if url.path == "/authorize":
            return self.authorize(q)
        if url.path == "/authorize/approve":
            return self.approve(q)
        self.send_page(404, "not found")

    def metadata(self):
        document = {
            "issuer": self.base,
            "authorization_endpoint": self.base + "/authorize",
            "token_endpoint": self.base + "/token",
            "response_types_supported": ["code"],
            "grant_types_supported": ["authorization_code", "refresh_token"],
            "code_challenge_methods_supported": ["S256"],
            "token_endpoint_auth_methods_supported": ["none", "client_secret_post"],
            "scopes_supported": ["read", "write"],
        }
        if ARGS.mode != "no-registration":
            document["registration_endpoint"] = self.base + "/register"
        return document

    def authorize(self, q):
        with LOCK:
            STATE["authorize_requests"] += 1
            STATE["last_authorize"] = q
        problems = []
        if q.get("response_type") != "code": problems.append("response_type must be code")
        client = q.get("client_id", "")
        with LOCK:
            registered = REGISTERED.get(client)
        if client != ARGS.client_id and registered is None: problems.append("unknown client_id")
        if q.get("code_challenge_method") != "S256": problems.append("code_challenge_method must be S256")
        if not q.get("code_challenge"): problems.append("code_challenge is missing")
        if not q.get("state"): problems.append("state is missing")
        if not q.get("resource"): problems.append("resource is missing")
        redirect = q.get("redirect_uri", "")
        if not is_loopback_callback(redirect):
            problems.append("redirect_uri must be http://127.0.0.1:<port>/callback")
        elif registered is not None and redirect not in registered["redirects"]:
            problems.append("redirect_uri is not one this client registered")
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
        raw = self.rfile.read(length).decode() if length else ""
        if url.path == "/mcp":
            # A hosted MCP server that advertises where its sign-in lives, the way the MCP authorization specification says.
            return self.send_json(401, {"error": "unauthorized"}, {
                "WWW-Authenticate": 'Bearer resource_metadata="' + self.base + '/.well-known/oauth-protected-resource"'})
        if url.path == "/register":
            if ARGS.mode == "no-registration":
                return self.send_page(404, "not found")
            return self.register(raw)
        form = {k: v[0] for k, v in parse_qs(raw).items()}
        if url.path != "/token":
            return self.send_page(404, "not found")
        with LOCK:
            STATE["token_requests"] += 1
        client = form.get("client_id", "")
        if client == ARGS.client_id:
            if not secrets.compare_digest(form.get("client_secret", ""), ARGS.client_secret):
                return refuse(self, 401, "invalid_client", "client authentication failed")
        else:
            with LOCK:
                registered = REGISTERED.get(client)
            if registered is None:
                return refuse(self, 401, "invalid_client", "unknown client_id")
            if registered["method"] == "none":
                if form.get("client_secret", "") != "":
                    return refuse(self, 401, "invalid_client", "this client authenticates without a secret")
            elif not secrets.compare_digest(form.get("client_secret", ""), registered["secret"]):
                return refuse(self, 401, "invalid_client", "client authentication failed")
        grant = form.get("grant_type")
        if grant == "authorization_code":
            return self.exchange(form)
        if grant == "refresh_token":
            return self.refresh(form)
        refuse(self, 400, "unsupported_grant_type", "unsupported grant_type")

    def register(self, raw):
        """RFC 7591 registration, as strict as a real provider: the name, a loopback redirect and a method it supports are required."""
        try:
            body = json.loads(raw or "{}")
        except ValueError:
            return refuse(self, 400, "invalid_client_metadata", "the body is not JSON")
        if not isinstance(body, dict):
            return refuse(self, 400, "invalid_client_metadata", "the body is not an object")
        with LOCK:
            STATE["registrations"] += 1
            STATE["last_registration"] = body
        problems = []
        if not isinstance(body.get("client_name"), str) or not body.get("client_name").strip():
            problems.append("client_name is required")
        redirects = body.get("redirect_uris")
        if not isinstance(redirects, list) or len(redirects) != 1 or not isinstance(redirects[0], str):
            problems.append("exactly one redirect_uri is required")
        elif not is_loopback_callback(redirects[0]):
            problems.append("redirect_uri must be http://127.0.0.1:<port>/callback")
        method = body.get("token_endpoint_auth_method", "client_secret_basic")
        if method not in ("none", "client_secret_post"):
            problems.append("token_endpoint_auth_method must be none or client_secret_post")
        if problems:
            return refuse(self, 400, "invalid_client_metadata", "; ".join(problems))
        client_id = "dcr-" + secrets.token_urlsafe(12)
        secret = "" if method == "none" else "dcs-" + secrets.token_urlsafe(12)
        with LOCK:
            REGISTERED[client_id] = {"secret": secret, "method": method, "redirects": [redirects[0]]}
        answer = {"client_id": client_id, "token_endpoint_auth_method": method, "redirect_uris": [redirects[0]],
                  "grant_types": ["authorization_code", "refresh_token"], "response_types": ["code"]}
        if secret:
            answer["client_secret"] = secret
        self.send_json(201, answer)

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
    p.add_argument("--mode", default="normal",
                   choices=["normal", "no-registration", "expired-code", "burn-code", "redirect-mismatch", "authorize-rejects-redirect"])
    p.add_argument("--client-id", default="trex-test-client")
    p.add_argument("--client-secret", default="correct-horse-battery")
    ARGS = p.parse_args()
    folder = tempfile.mkdtemp(prefix="trex-oauth-stub-")
    cert, key = os.path.join(folder, "cert.pem"), os.path.join(folder, "key.pem")
    subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-keyout", key, "-out", cert, "-days", "1",
                    "-subj", "/CN=127.0.0.1", "-addext", "subjectAltName=IP:127.0.0.1"], check=True, capture_output=True)
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    context.load_cert_chain(cert, key)
    server = LoopbackServer(("127.0.0.1", 0), Handler)
    server.socket = context.wrap_socket(server.socket, server_side=True)
    thumb = hashlib.sha256(ssl.PEM_cert_to_DER_cert(open(cert).read())).hexdigest()
    print(json.dumps({"port": server.server_address[1], "thumbprint": thumb}), flush=True)
    server.serve_forever()


if __name__ == "__main__":
    main()
