# The MCP catalog

The Tools page has a **Catalog** tab: open-source MCP servers grouped by the program a person actually has open, so nobody has to
know the word "MCP" or a server's package name to find one. Every row says whether the server is free or paid, what the paid part is, and
what account or key it needs and whose, so a person can decide before they start. Adding a server and connecting it is one action: T-Rex installs the pinned
package, stores any setting the person enters, hands the tools to the enabled agents, and tests the connection with the MCP handshake and
one read-only call.

The catalog lives in `src/Trex.Core/Skills/mcp-catalog.json` and is embedded in the build. It is a second catalog, not a replacement:
`skills-catalog.json` keeps the reviewed instruction skills and the MCP entries that need a metered account of their own or have no repository
to check, and the program index points at either file's ids.

## What gets in

1. **Cost stated, never assumed.** Every entry says whether it is free, free with a paid tier, or paid, and a paid or free-tier entry says
   in one sentence what the paid part is: which plan, quota or card the service asks for, and what stays free. Nothing is kept out for cost.
   A server that needs a subscription is listed with that named on its row, and the free entry that serves the same need sits beside it
   wherever one exists. `McpCatalog.Problems` refuses an entry that states no cost, and refuses a paid or free-tier entry with no sentence
   saying what the paid part is. The tab's own count reads "free or paid, said on each row": the old line, "free and open source", stopped
   being true the moment a paid entry was listed under it.
2. **Account or key stated, never assumed.** An entry that needs an account carries `auth`: whose account, what the value is, and where it
   is made. An entry that needs neither carries no `auth` block and no secret setting, so its row shows nothing to enter.
3. **Open source wherever a free open-source option exists.** The licence is read from the licence file at the pinned commit and recorded
   with its SHA-256. A repository with no licence file is refused.
4. **Pinnable.** A local entry starts an exact npm or PyPI version, and that version is the one recorded in its evidence. A hosted entry starts
   nothing: it records the endpoint it connects to, and the repository's README documents that endpoint.
5. **For a program a person has.** Every entry belongs to at least one program, and every program belongs to a group.
6. **Evidenced in the entry, not in the file.** Every server the tab offers records what was checked on the entry itself: a repository
   pinned to a commit, the licence file with its SHA-256 and the identifier read from that file, and the README hash. That holds whether
   the entry lives in `mcp-catalog.json` or among the MCP entries `skills-catalog.json` carries. `McpCatalog.Problems` enforces it at load
   for this file and `McpCatalog.Proven` enforces it for the other, so a second path into the tab cannot skip the check. A server no
   repository can vouch for is named in the gaps list below and left out.

Nothing here tells anyone they may not use software they already own, or that they may not pay for software they want. Their own
subscriptions, their own copies and their own licences are theirs. What the catalog owes them is the truth about the price on the row they
are reading, and a free way to do the same work where one exists.

## What the agent reads

A person choosing a tool reads its card. An agent choosing in Auto or Full access never sees the card: it reads `guidance`, which
states what the server is, what it is good for, when it fits and when it does not. That text is written as statements about the server,
never as orders to the reader, because an entry that says "use this for X" turns a choice into an obligation. `McpCatalog.Problems`
refuses an entry without it.

A hosted entry also says, in that same text, who receives the requests: the company that runs the endpoint, named plainly. A hosted server
sends the person's work to somebody else's machine, and the agent choosing in Auto access is making that decision on their behalf, so the
destination belongs where the agent reads it rather than in a footnote.

## The evidence on every entry

| Field | What it is |
| --- | --- |
| `verify.repository` | The repository the package comes from. |
| `verify.commit` | The commit the licence and README were read at. |
| `verify.license.path`, `.sha256`, `.spdx` | The licence file, its SHA-256, and the identifier read from the file itself. |
| `verify.readme.path`, `.sha256` | The README at the same commit. |
| `verify.package` | npm or PyPI name and the exact version the entry starts. Empty for a hosted entry. |
| `verify.endpoint` | The hosted endpoint the entry connects to, identical to `mcp.url`. Empty for a local entry. |
| `verify.binding` | `package-metadata` when the package registry itself names the repository; `readme-documents-package` when it does not and the repository's README documents the package; `readme-documents-endpoint` for a hosted entry, whose README documents the endpoint. |
| `verify.checked` | The date all of the above was checked. |

`McpCatalog.Problems` enforces this at load and in tests: an entry that fails is dropped one by one, so a broken entry never hides the rest
and nothing unverified reaches the Tools page. `McpCatalogTests` runs the same checks over the shipped catalog.

An entry carries one complete set of one of two shapes, and never half of each: a local server records its package and no endpoint, a hosted
server records its endpoint and no package. The test that used to say "every entry is pinned to a package version" now says that, which is the
stronger statement: it fails on a hosted entry with a stray package field and on a local one with a stray endpoint.

Re-check the whole catalog (network required):

```
python3 tools/verify-mcp-catalog.py
```

It re-reads every licence and README at its pinned commit, compares the hashes, and exits non-zero on any drift. A changed licence at a
newer commit is a new decision, not an automatic update.

## Settings

A server's settings are named in `mcp.secret_env` and labelled in `mcp.secret_labels`. The connect wizard asks for every one of them in the
same dialog, so a server that needs a site address, a user and a token is still one action. Values go to the operating system's secure
store and reach the server only as environment variables, never on a command line.

Servers that cannot start without a path (`path_argument`: `folder` or `file`) get the project the person has open, or a single file they
choose. Nothing is guessed.

## Where a value comes from

A server that asks for a token or a connection string carries the answer with the field, so nobody is left guessing where the value is made.
`mcp.secret_notes` holds one line per setting name, and `auth.note` holds the entry's sentence for the field named in `auth.secret`. Where the value
is made on a page of its own, `auth.setup_url` is that page and the dialog offers it as "Where to get it". Where it is made inside a program the
person already has, `setup_url` stays empty and the sentence names the screen instead.

Two entries need the extra line in this file, because their row reads simpler than the job:

- **Trello.** Trello now issues an API key only from inside a Power-Up, so the person has to create or open one, use the Power-Up's Trello Auth
  tab, and generate the key and its token there. The sentence says that in its first five words. Treat this entry as harder than its one-line
  setup suggests when judging how much of the catalog a person can finish unaided.
- **Google Workspace.** The page for `auth.setup_url` comes from Google's own MCP setup guide. Nobody here opened it, because it needs a Google
  sign-in, so the sentence also carries the path in words (Google Cloud console, APIs and Services, Credentials, Create credentials, OAuth client
  ID, Desktop app). If the link ever goes stale the person can still reach the client from that path.

## Coverage: need by need, the free entry and the paid one beside it

A row with **none** in the free column is a gap this catalog still has, not a decision to leave it empty. A row with **none** in the paid
column has no paid server worth listing yet.

| Need | Free entry | Paid entry beside it | What the paid part is |
| --- | --- | --- | --- |
| Web search | DuckDuckGo, SearXNG, Web Research (Fetch) | Brave Search; Exa; Tavily; Firecrawl | Brave needs a card since its free search API ended in 2026; the other three give a monthly credit allowance, then a paid plan |
| Azure resources | **none**, and none is possible | Microsoft Azure | What is paid for is Azure itself: the subscription and the services it bills. There is no free alternative to an Azure subscription, so this row is a fact about Azure rather than a gap in the catalog |
| Code security | **none** | Snyk | The free plan caps tests per month |
| Library documentation | AWS Docs, Cloudflare Docs | Context7 | Free for public libraries, paid for private ones and higher limits |
| Design files | draw.io diagrams, Inkscape | Figma | Dev Mode needs a paid Figma seat |
| Databases | PostgreSQL, MySQL, SQLite, MongoDB, Redis | Supabase | The Supabase project it reads is on your own plan |
| Error monitoring | **none** | Sentry | Your Sentry plan's quota |
| Team chat | Slack, the community server | **none** | Slack's own hosted server needs an OAuth app T-Rex does not run yet |
| Translation | LibreTranslate | **none** | The free entry needs a server address you run yourself, or a key from libretranslate.com |
| Images and OCR, video editing | **none** | **none** | No server with a verifiable repository and a published package was found in this pass. Speech to text is not in this row: T-Rex does its own dictation for the person using the app, so it does not depend on the catalog |

## What is not in the catalog, and why

These were looked for and left out. An empty slot beats a plausible link. The servers that were once on this list for their price are no
longer here: they are in the catalog with their cost on the row, and the coverage table above says what sits beside each one.

This table is descriptive, not authoritative. The set that decides what the app offers is `McpCatalog.Unproven` in
`src/Trex.Core/Skills/McpCatalog.cs`, which the app and `McpCatalogTests` both read, and the catalogue lane's scripts read it from there
rather than keeping a copy. If the two ever disagree, the code is right and this table is stale.

| Program | Why it is not here |
| --- | --- |
| SketchUp | The published servers are desktop-extension bundles (`.mcpb`) that T-Rex cannot start; no npm or PyPI package exists. |
| Rhino | No server with a published package and a verifiable repository was found. |
| KiCad | The PyPI package declares no repository, so there is nothing to verify it against. |
| OpenSCAD | The npm package's repository has no licence file. |
| AutoCAD (community) | The most complete community server ships an end-user licence agreement, not an open-source licence. T-Rex's own Autodesk AI Bridge covers AutoCAD instead. |
| Elasticsearch | The official server is deprecated by its maintainer. |
| Slack (Slack's own server) | Slack's hosted server needs an OAuth app, which T-Rex does not run yet. The community server that takes a token you make is in the catalog instead. |
| Spotify | No server with a published package and a verifiable repository was found. Playback control also needs a paid Spotify plan, which on its own would no longer keep it out. |
| Unity, Unreal | No package with a verifiable repository was found. |
| Telegram | The session string has to be generated by the provider's own tooling before the server can start. |
| Unity | Installed from a Git URL inside Unity plus a Python package with no published release, so there is no version to pin. |
| Storybook | Published from the Storybook monorepo, not from the add-on's own repository, and needs a running Storybook; left for a pass that can pin it honestly. |
| Grafana | Ships as a container or a binary, never as an npm or PyPI package, so this catalog cannot start it. |
| Puppeteer | Archived by its maintainer; the Playwright server covers the same work. |
| REA, Scrapling | Left out on the rule against circumvention: a reverse-engineering toolkit, and a scraper that advertises bypassing a site's bot protection. |
| Microsoft Learn | A hosted service with no published repository: there is no commit, licence file or package to check, so nothing about it can be verified. |
| DeepWiki | Same: a hosted service described only on its vendor's own page. |
| Linear | Same: Linear's hosted server, with no public source. |
| Linear (browser sign-in) | The same hosted server as the row above, connected by signing in rather than with a key. The OAuth flow is real and the endpoints are cited from Linear's own metadata, but there is still no repository to pin, so it stays out of the tab for evidence, not for doubt about the flow. |

## Related

- `docs/SKILLS.md` for instruction skills, permissions and the install pipeline.
- `docs/environment/MCP.md` for the MCP boundary and review questions.
