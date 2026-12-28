# FOG Project integration for NTLike: research report

**Versions examined (all clones read-only)**
- **SRV**: `/home/user/fogproject/fogproject`, the FOG server. One shallow commit, `cd60b891` "Stable Release - 1.8.1.30" (2026-12-18). `packages/web/src/Base/System.php:70-115` defines `FOG_VERSION '1.8.1'`, `FOG_CHANNEL 'Stable'`, `FOG_SCHEMA 570` and `FOG_CLIENT_VERSION '0.13.0'`. Unless noted, SRV paths are relative to `packages/web/`. Paths starting `docs/`, `lib/` or `tests/` are relative to the repo root.
- **FC**: `/home/user/fogproject/fog-client`, the legacy FOG Client 0.13.0 (commit `610ad5f`).
- **FA**: `/home/user/research-src/fog-agent`, the FOG Agent (Go), HEAD `a4075ec` (2026-12-17). I cloned it after `add_repo` (read access) because the SRV web UI says *"The agent replaces the FOG Client"* (`src/Pages/ClientManagement.php:101`).
- **WB**: wimboot v2.9.0 source, fetched from `https://raw.githubusercontent.com/ipxe/wimboot/v2.9.0/src/{cmdline.c,main.c,efifile.c,wim.c,wim.h}`.
- **FOS**: `https://raw.githubusercontent.com/FOGProject/fos/master/Buildroot/board/FOG/FOS/rootfs_overlay/usr/share/fog/lib/funcs.sh`.
- WebFetch could not resolve **ipxe.org** or **docs.fogproject.org**, so nothing comes from FOG's online docs. Those hosts must be allowed in the session's network settings to check them. Everything below comes from source code unless it is marked "community" or "web".
- Confidence is shown as **H** (high), **M** (medium) or **L** (low).

---

## Key facts for implementers

1. **Two API prefixes.**
   - `https://<fog>/fog/api/v1/<route>` is versioned. Errors are RFC 9457 `application/problem+json`. Create returns 201 with a `Location` header. Integers, booleans and RFC 3339 UTC timestamps are typed. Lists use `{data,page,links}`.
   - `https://<fog>/fog/<route>` is unversioned and frozen (1.x DataTables shapes, mostly string values).
   - Use **v1** for NTLike. [SRV `docs/adr/0050-...md:157-170,261-372`; H]
2. **v1 refuses every credential over plain HTTP.** Bearer, Basic, `fog-api-token`/`fog-user-token` and the session cookie all get `403 {"error":"An API credential is accepted over HTTPS only.","code":"auth.tls_required"}`. Exceptions: the setting `FOG_API_ALLOW_HTTP=1`, or a trusted proxy (`FOG_API_TRUSTED_PROXIES` plus `X-Forwarded-Proto: https`). `oauth/token` over HTTP always returns `400 invalid_request`. Unversioned routes still work over HTTP but send `Deprecation: @1797206400` (2026-12-14) and a `Link` header. [SRV `src/Router/Route.php:1738-1781`; `src/Router/OAuthToken.php:573-588`; H]
3. **Trust and pinning.** FOG uses its own CA by default. It is published at `/fog/management/other/ca.cert.pem` and `.../ca.cert.der`. Its SHA-256 is in FOG Configuration > Certificates, **Root** row. NTLike's `HttpClient` should pin that root, as the fog-agent does. [FA `docs/install-windows.md:29-75`; FA `internal/enroll/caprobe.go:21`; SRV `lib/common/functions.sh:17179,17487,17813`; H]
4. **Machine credential: Bearer API token.**
   - Header: `Authorization: Bearer fog_<128 hex>`.
   - Tokens are created in the UI only (Administration > API > API Tokens in 1.8.1). They are shown once, stored SHA-256 hashed, scoped, with optional expiry.
   - Alternative: OAuth2 client credentials at `POST /fog/api/v1/oauth/token`, which issues a 3600 s Bearer token by default.
   - [SRV `src/Items/APIToken.php:31-34,54,147-161,280`; `docs/adr/0027-*`, `0054-*`; `src/Items/OAuthClient.php:66-75`; `docs/release/1.8.1-release-notes.md`; H]
5. **Legacy header pair.** `fog-api-token` (server-wide) plus `fog-user-token` (per user, user needs the API flag), or `fog-api-token` plus HTTP Basic. Both header values are **base64**: send them exactly as the UI shows them. [SRV `src/Router/Route.php:4797-4873,5110-5115,5317-5419`; H]
6. **Scopes NTLike needs.**
   - Class nodes: `host.view host.create host.edit host.task image.view image.create image.edit group.view group.edit group.task task.view task.task snapin.view snapin.create storagegroup.view storagenode.view ipxe.view ipxe.create ipxe.edit`.
   - Task types, one each: `tasktype.1 tasktype.2 tasktype.8 tasktype.17`.
   - `agent.enroll`, which must be **named explicitly** for minting agent tokens; `*` does not cover it.
   - Note that `pxemenuoptions` maps to the `ipxe` node, and `os`/`imagetype`/`imagepartitiontype` map to the `image` node.
   - [SRV `src/Auth/Authorization.php:612-635,703,774-778,855-945,1135,4484-4530`; H]
7. **Register a host.** `POST /fog/api/v1/host` with:
   - `name`: at most 15 characters, matching `^[\w!@#$%^()\-'{}\.~]{1,15}$`, unique.
   - `macs`: an array whose first entry becomes primary.
   - `imageID`, plus the AD fields.
   - MACs are stored lowercase as `aa:bb:cc:dd:ee:ff`. [SRV `src/Items/Host.php:784`; `src/Items/MACAddress.php:39-42,196-208,358-376`; `Route.php:13608-13697`; H]
8. **`ADPass` is write-only and never returned.** It is stored as typed. On read it is AES-decrypted if it contains `|` (a non-decryptable value comes back as `''`), then strict-base64-decoded if it round-trips. **Send `base64(UTF-8 password)`**: that avoids both traps. [SRV `src/Base/FOGBase.php:3270-3307`; `src/Items/FosSecret.php:32-37`; H]
9. **Domain-join credentials are only released after vouching.**
   - The legacy client gets `ADPass` and the product key only if its key is "vouched". That happens on its first handshake within `FOG_AGENT_ENROLL_DEPLOY_WINDOW` (24 h) of a FOG deploy of that host, or when an admin clicks "Approve FOG Client" in the UI. There is no REST route for that; `sec_vouched` is server-owned.
   - The fog-agent is auto-approved by an enrollment **TOKEN** or by a recent FOG deploy.
   - So for WDS- or USB-installed machines, use the fog-agent with a TOKEN, or join the domain in unattend.
   - [SRV `src/Client/HostnameChanger.php:42-118`; `src/Base/FOGPage.php:4330-4440`; `src/Agent/Enrollment.php:565-640`; `commons/schema.php:10868-10878`; H]
10. **Create a task.** `POST /fog/api/v1/host/{id}/task {"taskTypeID":2,...}` returns `201 {"tasks":[{"id":N,"url":"/fog/api/v1/task/N"}]}`.
    - Precondition failures come back as **500 with the detail redacted**: host already in an active task, image invalid or disabled. **Check before you create.**
    - [SRV `Route.php:12974-13188` (catch at 13154-13187); `docs/adr/0049-*:123-131`; `src/Items/Host.php:1794-2060`; H]
11. **IDs.**
    - Task types: 1 Deploy, 2 Capture, 8 Multi-Cast, 15/16 Deploy/Capture-Debug, 17 Deploy - No Snapins.
    - Task states: 1 Queued, 2 Checked In, 3 In-Progress, 4 Complete, 5 Cancelled, 6 Failed.
    - OS: 9 Windows 10, 10 Windows 11, 11 Windows Server.
    - Image type: 1 `n` (Single Disk - Resizable).
    - Partition type: 1 `all`.
    - Image format: `"5"` (Partclone Zstd, the UI default).
    - [§4; H]
12. **Poll progress.** `GET /fog/api/v1/task/{id}` gives `stateID, pct, percent, bpm, timeElapsed, timeRemaining, dataCopied, dataTotal`. Or subscribe to webhooks `task.completed`, `task.failed`, `task.canceled`, which carry `X-FOG-Event`, `X-FOG-Delivery`, `X-FOG-Timestamp` and `X-FOG-Signature: v1=<hex HMAC-SHA256(secret, "<ts>.<eventID>.<body>")>`. [SRV `docs/adr/0050:418-421`; `src/Webhook/Outbox.php:49-63`; `src/Webhook/Signer.php:40-75`; `src/Service/WebhookSender.php:610-615`; H]
13. **WinPE boot.**
    - FOG 1.8 ships wimboot v2.9.0 at `/fog/service/ipxe/wimboot`. It is an x86-64 PE with Microsoft UEFI CA 2011/2023 signatures (I checked the bytes).
    - WinPE media is a set of `bcd`, `boot.sdi`, `boot.wim` stored at `/opt/fog/winpe/<id>/`. It can only be uploaded through the **web page** (Imaging > Boot > WinPE Boot Media); it is not a REST class.
    - The menu entry is a `pxemenuoptions` row with `winpeID`, and that **is** REST-writable.
    - [SRV `service/ipxe/wimboot`; `src/Util/WinpeStore.php:22-200`; `src/Auth/Authorization.php:865-868`; `src/Items/PXEMenuOptions.php:46-70,452-500`; H]
14. **Custom iPXE entries (`pxemenuoptions.params`).**
    - The script is validated: a duplicate label is an error, and names that are reserved labels are refused.
    - FOG **appends** `param sysuuid ...` lines and `goto bootme` to your script, so end it with `boot || goto MENU`.
    - Use `${boot-url}`, which is `<proto>://${fog-ip}/${fog-webroot}`.
    - [SRV `src/Boot/IpxeBootMenu.php:925-935,4066-4130`; `src/Boot/IpxeScriptCheck.php:43-86`; `src/Items/PXEMenuOptions.php` save(); H]
15. **Snapins.**
    - Create one with its file: multipart `POST /fog/api/v1/snapin/createwithfile`. The file field is `snapinfile`; the other fields use UI names (`snapin`, `packtype`, `rw`, `rwa`, `args`, ...).
    - The client refuses a snapin with an empty hash and verifies SHA-512.
    - A "Snapin Pack" is a zip. The client extracts it to `<client dir>\tmp\<snapin name>` and substitutes `[FOG_SNAPIN_PATH]` in `runWith`/`runWithArgs`.
    - [SRV `src/Items/Snapin.php:517-660`; FC `Modules/SnapinClient/SnapinClient.cs:76-185`; H]
16. **The server now recommends the FOG Agent.**
    - MSI properties: `SERVER`, `CAFINGERPRINT`, `CA`, `TOKEN`, plus legacy `WEBADDRESS`/`WEBROOT`.
    - Service `fog-agent`, binary `%ProgramFiles%\FOG\fog-agent.exe`, state in `%ProgramData%\FOG\agent`.
    - It waits for `HKLM\SYSTEM\Setup\State\ImageState` = `IMAGE_STATE_COMPLETE` (or absent), so it needs no sysprep special-casing.
    - [FA `build/msi/fog-agent.wxs:69-75,120-152`; FA `cmd/fog-agent/setupstate*.go`; H]
17. **Legacy FOG Client MSI.**
    - Properties: `WEBADDRESS` (host only), `WEBROOT` (default `/fog`), `HTTPS`, `USETRAY`, `ROOTLOG`.
    - Service `FOGService`, installed to `ProgramFilesFolder\FOG` (an x86 MSI, so `C:\Program Files (x86)\FOG`).
    - The installer must reach the server (it downloads the CA; on failure the install fails).
    - The MSI does not start the service.
    - [FC `MSI/Product.wxs`, `MSI/Files.wxs`, `SetupHelper/*`; H]
18. **1.8 moved post-download scripts.** They are now on the FOG server at `/opt/fog/fos-scripts/<storageGroupID>/postdownload/`, served to FOS **without a token**. Never put secrets in them. [SRV `docs/adr/0047-*`; H]

---

## 1. REST API fundamentals

### 1.1 Base path and routing
- **Entry point.** `api/index.php:14-19` does `require '../commons/base.inc.php'; new Route();`.
  - Router: FastRoute with AltoRouter-syntax translation (`LongestFirstRouteParser`) [`src/Router/Route.php:2025-2043`]. H.
  - The installer rewrites every non-file path under the webroot to `api/index.php`, so `/fog/host` works as well as `/fog/api/v1/host`. H, from my earlier reading of the installer rewrite.
- **Path constants.**
  - `API_V1_SEGMENT='api/v1'` and `AGENT_ROUTE_SEGMENT='agent/v1/'` [Route.php:130-199]; `_logicalPath()` strips `<webroot>api/v1` [Route.php:1536-1551]. H.
  - Both prefixes share one route table; `oauth/token` and `imagetransfer` are v1-only.
  - `/agent/v1/*` is a separate agent protocol, not for NTLike.
- **Request ID.** Every response carries `FOG-Request-Id`; v1 errors also carry `instance: urn:fog:request:<id>` [Route.php constructor 1557-2023; ADR 0049]. H.

### 1.2 Authentication
Order: Bearer is tried first; otherwise the `fog-api-token` check, then user auth [Route.php:1557-2023, `_testBearer` 5234-5311, `_testToken` 4797-4873, `_testAuth` 5317-5419]. H.

| Scheme | Exact headers | Notes |
|---|---|---|
| Bearer API token (recommended) | `Authorization: Bearer fog_<128 hex>` | `fog_` + `bin2hex(random_bytes(64))` [APIToken.php:54,280]. Expired → 401 `auth.token_expired` + `WWW-Authenticate: Bearer error="invalid_token", error_description="The access token expired"`; bad → 401 `auth.token_invalid` "The bearer token is not valid." Not a REST class: created and revoked in the UI only [APIToken.php:31-34]. Optional max age via `FOG_API_TOKEN_MAX_DAYS` (default 0) [schema.php:15743]. H |
| OAuth2 client credentials | `POST /fog/api/v1/oauth/token`, `Content-Type: application/x-www-form-urlencoded`, body `grant_type=client_credentials[&scope=a b]`, client auth via `Authorization: Basic base64(client_id:client_secret)` (preferred) or body `client_id`/`client_secret` | Success: 200 `{"access_token","token_type":"Bearer","expires_in","scope"}` + `Cache-Control: no-store`. Errors: `{"error","error_description"}` with `invalid_request`, `invalid_client`, `unsupported_grant_type`, `invalid_scope`. v1 only (unversioned path → 404). The client is bound to an API-only user, and its scopes must be named; `*`, apitoken, oauthclient, user, usergroup and role are excluded. TTL from `FOG_OAUTH_TOKEN_TTL`, default 3600 s, clamped to 60..86400 [ADR 0054 D1-D3; OAuthClient.php:66-75,173-180]. Clients are created in the UI. H |
| Legacy pair | `fog-api-token: <base64>` + `fog-user-token: <base64>` | Server-side `trim(base64_decode(header))` [Route.php:5110-5115]. `FOG_API_TOKEN` is displayed already base64-encoded [src/Pages/FOGConfigurationPage.php:3159-3181]. The user must have the API flag. Since 1.8.0, opening the user page no longer writes a token; the legacy user token is write-only in the UI (Reset + save to get a value) [release notes 1.8.0:221-226; ADR 0027 amendment]. Failure → 401 `auth.token_invalid` "The API token is not valid." / `auth.unauthenticated`. H |
| Basic + api token | `Authorization: Basic ...` + `fog-api-token` | Still needs `fog-api-token` [Route.php:5317-5419]. H |
| Session cookie | browser cookie + `X-CSRF-Token` header (or `_csrf` field) on state-changing requests | `CSRF::requireForStateChanging()` [src/*/CSRF.php:58-62]. Not for NTLike. H |

- **Scope miss.** `403` with `WWW-Authenticate: Bearer error="insufficient_scope", scope="host.edit"` [release notes 1.8.0:228-257]. H.
- **Network restriction.** A role network restriction gives `403 auth.network_denied`. H.

### 1.3 Enablement, limits, public routes
- **`FOG_API_ENABLED`.** Defaults to `'1'` ("Enables API Access (Defaults to On)") [commons/schema.php:3692-3705,3839-3843]. It is an `INSERT IGNORE`, so an existing install keeps its stored value. When disabled, non-AJAX, non-agent requests get a **308** redirect to `<proto>://<host><webroot>management/index.php` [Route.php constructor]. H.
- **Rate limits.**
  - `FOG_API_RATE_LIMIT_ENABLED=1`, `..._PER_MINUTE=1200`, `..._ANON_PER_MINUTE=300`, `FOG_API_AUTH_FAIL_LIMIT=20` per `FOG_API_AUTH_FAIL_WINDOW=300` s [schema.php:15620-15645].
  - Exceeding them gives 429 `rate_limit.exceeded` or `rate_limit.auth_failures` [src/Router/ProblemCode.php:88-89].
  - H for the settings; M that a `Retry-After` header is sent.
- **Public routes (no auth).** `HEAD|GET /system/status`, `/system/info`, `/bandwidth/{dev}`, `agent/v1/enroll`, `oauth/token` (v1).
  - `system/info` returns `{"version":...,"paging":{"maxRows":10000,"expandMaxItems":2500,...}}`. A list request without `start`, or with `length=-1`, is capped at 10000 rows; explicit `start` + `length` is served as asked [tests/fixtures/api-snapshots/info-success.json]. M: the fixture says `1.6.0-snapshot`.
  - `GET /system/openapi` and `/swagger.json` need a login [ADR 0052 D8]. H.

### 1.4 Response formats and status codes
- **Errors (ADR 0049).**
  - Body: `{"type":"https://docs.fogproject.org/en/latest/1.6/kb/integrations/api-problems#<code>","title":"...","status":N,"detail":"...","instance":"urn:fog:request:<32hex>","code":"<code>","error":"<detail>"}`. Validation errors add `errors:[{"field","code","message"}]`.
  - `Content-Type: application/problem+json` on v1 (or when `Accept` asks for it).
  - **Branch on `code`**, not on text.
  - A 5xx `detail` is always redacted: "An internal error occurred. Quote the reference in `instance`..." [docs/adr/0049-*:1-131; tests/fixtures/api-snapshots/bad-bearer-401.json]. H.
- **v1 status rewrites** [src/Router/Problem.php:410-425]: 406 → 422; 400 with a `validation.*` code → 422; 403 `auth.out_of_scope` → 404 (you see "not found"). H.
- **Problem codes** [ProblemCode.php:72-122]:
  - `request.invalid` 400, `request.body_not_object` 400, `request.unknown_filter` 400, `request.method_not_allowed` 405 (with `Allow`), `request.refused` 406, `request.conflict` 409, `resource.duplicate` 409, `request.too_large` 413, `request.precondition_failed` 412.
  - `idempotency.key_invalid` 400, `idempotency.key_reused` 422, `idempotency.in_progress` 409.
  - `rate_limit.*` 429, `server.busy` 503.
  - `auth.unauthenticated|token_invalid|token_expired|token_revoked|bearer_required` 401; `auth.forbidden|csrf_invalid|out_of_scope|network_denied|tls_required` 403.
  - `validation.required|invalid|unknown_field` 400 (→ 422 on v1), `validation.failed` 422.
  - `route.not_found` 404, `server.internal|database` 500, `server.not_implemented` 501, `server.unavailable` 503.
  - H.
- **Success shapes, v1** [ADR 0050:261-372]:
  - GET one → 200 entity.
  - List → 200 `{"data":[...],"page":{"start","length","returned"},"links":{"next","prev"}}`. In cursor mode `page.start` is null.
  - Create → **201** + `Location: <webroot>api/v1/<class>/<id>` + entity.
  - PUT and PATCH are both partial updates → 200 entity.
  - Task create → 201 `{"tasks":[{"id":N,"url":"<webroot>api/v1/task/N"}]}`.
  - `PUT /{class}/join` → 202 with no body; `POST /group/join` → 201 with no body [OpenAPI.php:5074-5098].
  - Value typing: integers are numbers; `tinyint(1)` and `enum('0','1')` columns are JSON booleans; datetime is RFC 3339 UTC (`Z`); zero dates are null [src/Router/V1Shape.php:20-90].
  - Inbound datetimes must carry a zone, and a JSON boolean is accepted for a boolean column [ADR 0050:338-345].
  - H.
- **Success shapes, unversioned.**
  - Create → 200 entity.
  - Task create and cancel → 200 with a placeholder body (`""` or `[]`), so read IDs from the task list [OpenAPI.php:3826-3990,5111-5121].
  - List keys: `draw, recordsTotal, recordsFiltered, truncated, data[] (DT_RowId, mainlink HTML, ...), _searchtypes, _unadjustednote, _lang, recordsReturned, firstUrl, prevUrl, nextUrl, lastUrl` [tests/fixtures/api-v1-golden/list-host.json].
  - `count` → `{"total":N}`; `names` → `{"data":[{"id":"1","name":"..."}]}`; `ids` → `{"data":["1","2"]}` [golden count-host/names-host/ids-host].
  - H.
- **Concurrency.**
  - GET returns an `ETag`; `PUT` with `If-Match` gives 412 if the object changed [Route.php:12889-12965]. H.
  - `Idempotency-Key` header: printable ASCII, 1-255 characters, results kept 24 h [src/Router/Idempotency.php:70-78,145]. H.
- **Query parameters** [Route.php:2080-2121,2511-2700,8342-8371; ADR 0050 §9]:
  - `filter`: a URL-encoded `key=value&key2=a,b` string. Keys are the class's database fields. Operators use `key[gte]=x` with `gt|gte|lt|lte|ne|like`. Commas mean IN. `*` and `+` are wildcards. An unknown key gives 400 `request.unknown_filter` (→ 422 on v1). Only the `list|count|names|ids` routes accept `filter`; `current|active` and `search` do not.
  - Also: `start`, `length`, `sort` (comma list; `-` prefix for descending), `fields`, `cursor` (v1), `expand` (host: `snapins|printers|groups|modules`; at most 2500 items).
  - H.

### 1.5 OpenAPI and code generation
- The document is served at `GET /fog/api/v1/system/openapi` (v1) and at `/fog/system/openapi` or `/fog/swagger.json` (unversioned); a login is required.
- It is OpenAPI **3.0.3** (`OAS_VERSION` [OpenAPI.php:117]), with `bearerAuth`, `fogApiToken`, `fogUserToken`, `basicAuth`, plus an `oauth2` clientCredentials scheme on v1 [OpenAPI.php:1698-1775].
- NSwag, Kiota and similar generators can consume it. Official downstream clients are the FogApi PowerShell module and fog-sdk (also PowerShell) [docs/reviews/api-review-2026-12-10.md:145-146].
- H.

---

## 2. Route table
Paths are relative to `<webroot>` (`/fog/`), and every route also exists under `/fog/api/v1/` unless noted [Route.php:4255-4434]. Permissions: list/indiv/search/count/names/ids/active → `<node>.view`; create and `POST join` → `.create`; update and `PUT join` → `.edit`; delete → `.delete`; task and cancel → `.task` [Authorization.php:612-635]. H.

| Method | Path | Purpose / body |
|---|---|---|
| GET/HEAD | `/system/status`, `/system/info` | public health/version |
| GET | `/system/openapi`, `/swagger.json` | OpenAPI document (login) |
| POST | `/oauth/token` | v1 only (form-urlencoded) |
| GET | `/{class}` · `/{class}/list` · `/{class}/all` · `/{class}/list/{whereItems}` | list (+ `?filter=` etc.) |
| GET | `/{class}/{id}` | single |
| GET | `/{class}/search/{item}` | name/id search; **host also matches MACs** (`hostMAC.hmMAC LIKE %item%`) [Route.php:10551-10600,10710-10770] |
| GET | `/{class}/count/{whereItems}?` · `/{class}/names/{whereItems}?` · `/{class}/ids/{whereItems}?/{getField}?` | compact reads |
| GET | `/{activeclass}/current` · `/{activeclass}/active` | active tasks etc. (`task`: stateID queued 1-2 or in-progress 3) [Route.php:1268-1276,14440-14466] |
| POST | `/{class}` · `/{class}/create` · `/{class}/new` | create (JSON body). v1 refuses `POST /task` and `/hostdirectory` with 405 [Route.php:13758-13857] |
| PUT/PATCH | `/{class}/{id}` · `/{class}/{id}/update` · `/{class}/{id}/edit` | partial update |
| DELETE | `/{class}/{id}` · `/{class}/{id}/delete` · `/{class}/{id}/remove` | delete |
| PUT | `/{class}/join` | bulk edit: fields + `"ids":[...]` → 202 |
| POST | `/group/join` | `{"names":[...]}` creates groups → 201 |
| POST | `/{taskingclass}/{id}/task` | create a task (classes: host, group, multicastsession, scheduledtask, snapinjob, snapintask, task, filedeletequeue [Route.php:1196-1205]) |
| DELETE | `/{taskingclass}/{id}/cancel` | cancel |
| POST | `/snapin/createwithfile` | multipart create with file |
| POST | `/storagegroup/{id}/uploadsnapinfiles` | multipart `snapinfiles[]` → 204 |
| GET | `/pendingmacs` · `/whoami` · `/availablekernels` · `/availableinitrds` · `/logfiles/{id}` | misc |
| GET/POST | `/search` · `/unisearch` (`?q=&limit=`) · `/search/{item}/{limit}?` | universal search |
| GET/POST | `/{class}/export` · `/{class}/import` | CSV |
| GET/POST | `/agent/tokens` · `/agent/token`; DELETE `/agent/token/{id}` | fog-agent enrollment tokens |
| GET/POST | `/agent/enrollments` · `/agent/enrollment/{id}/{approve\|deny}` | approve or deny agents |
| GET/POST/PUT/PATCH/DELETE | `/webhook`, `/webhook/{id}`, `/webhook/{id}/rotate|test|deliveries`, `/webhook/delivery/{id}/redeliver` | webhooks |
| other | `/image/{id}/integrity|verify|generations...`, `/imagetransfer` (v1 + Bearer only), `/system/export`, `/system/userpref(s)`, `/system/savedfilter(s)`, `/settings/cache*`, `/plugin/{id}/install`, `/bootpin/{id}`, `/network/leases/import` | not needed by NTLike |

- Unmatched paths → 404 problem. Wrong method → 405 + `Allow`. A class you cannot view → 403 first.
- Relevant classes in `$validClasses` [Route.php:1115-1190]: host, macaddressassociation, image, imageassociation, group, groupassociation, snapin, snapinassociation, snapingroupassociation, storagegroup, storagenode, os, imagetype, imagepartitiontype, task, tasktype, taskstate, tasklog (read-only), pxemenuoptions, multicastsession, scheduledtask, snapinjob, snapintask. H.

---

## 3. Object schemas
Friendly field name ← DB column. "SO" means server-owned (a write is refused); "never returned" means stripped from output [Route.php:667-805 sensitive fields, 862-1019 server-owned].

**host** (`hosts`) [src/Items/Host.php:59-197; schema-expected.php:855; OpenAPI fixture]
- **Writable fields:**
  - `id`, `name` (hostName varchar(16), at most 15 per regex, UNIQUE, required), `description`, `ip`
  - `imageID` (hostImage int NULL), `building`, `kernelArgs` (250), `kernel`, `kernelDevice` (hostDevice), `init`
  - `useAD` (**char(1)**: `"1"`, `"0"` or `""`; stays a string on v1), `ADDomain` (250), `ADOU` (longtext; the legacy client strips `;`), `ADUser` (250), `ADPass` (writable, never returned)
  - `productKey` (writable, never returned), `pending` (tinyint, default 0, bool on v1), `enforce` (tinyint, default 1)
  - `printerLevel`, `biosexit`, `efiexit`, `hardwareModelID`, `siteScopeID`
- **SO:** `pub_key, sec_tok, prev_sec_tok, sec_time, sec_vouched, token, lastping, lastcheckin, agentCheckin, agentUpdateState, sbstate, sbstatetime, authFail*`.
- **Read-only extras:** `primac, mac, macs, imagename, image, groups, task, snapinjob, inventory, printers, snapins, modules, ...`.
- **Write-only associations, on create** [Route.php:13608-13697]: `primac`, `mac`, `macs` (merged, primac first, de-duplicated; the first becomes primary), `snapins`, `printers`, `modules`, `groups` (ID arrays).
- **On edit** [Route.php:11375-11605]: `macs`, `snapins`, `printers`, `modules` and `groups` are each **full replace**. `primac` set to one of the host's own additional MACs swaps the primary (200).
- A MAC owned by another host → 409 `resource.duplicate` (fields mac/primac/macs) [ADR 0050].
- H.

**macaddressassociation** (`hostMAC`)
- Fields: `id` hmID, `hostID` (required), `mac` (required, varchar(59), stored `aa:bb:cc:dd:ee:ff`), `description`, `pending`, `primary`, `clientIgnore`, `imageIgnore` (all tinyint(1)).
- Input MACs may use `:` or `-` separators, Cisco dotted `xxxx.xxxx.xxxx`, or 12 bare hex characters [MACAddress.php:39-42,178-208]. H.

**image** (`images`) [src/Items/Image.php:37-148; schema-expected]
- **Fields:**
  - `id`, `name` (varchar(40) UNIQUE, required), `description`, `path` (folder under the node's image root, required)
  - `imageTypeID` (required), `imagePartitionTypeID` (**DB NOT NULL with no default**, so always send it, e.g. 1), `osID` (required)
  - `format` (char(1), `"0"`..`"6"` or `""` [Route.php:11700-11760]), `compress` (int, UI slider 0-22), `protected`
  - `isEnabled` (default 1), `toReplicate` (default 1), `allowRemotePull` (default 0), `archiveKeep`, `archID`, `sectorsize`, `size`/`srvsize`, `deployed`, `magnet`
  - `generation` (SO)
- **Associations** on create/edit: `hosts`, `storagegroups` (full replace on edit). No default storage group is added by the API. The primary group falls back to the lowest associated ID [Image.php:734-750].
- Path rules [Image.php save()]: no control characters, not `.` or `..`, not the reserved `.chunks` or `.fog-pull`, no overlap with sync paths. The UI also forbids `postdownloadscripts`, `dev` and duplicate paths [src/Pages/ImageManagement.php:485-545]; I did not find those last checks on the API path.
- H.

**group** (`groups`)
- Fields: `id`, `name` (varchar(50), required), `description`, `order`, `expectedHosts`, `kernel`, `kernelArgs`, `kernelDevice`, `init`, `autoSpeedSplit`. Read-only: `hostcount`, `members`.
- On create, `hosts` is accepted (with `imageID` applied to them only together with `hosts`), plus `snapins`, `printers`, `modules`.
- On edit, `hosts` is a full replace of the visible members. **`snapins`, `printers` and `modules` on a group edit also act as full replace**: everything not listed is removed for the group, then the listed items are added. `imageID` assigns that image [Route.php:11375-11605].
- Additive membership: `groupassociation` with `{"hostID":..,"groupID":..}` (both required; gmHostID, gmGroupID).
- H (M for the exact removal scope of group `snapins`/`printers`/`modules`).

**snapin** (`snapins`)
- Fields: `id`, `name` (varchar(200), required, unique), `description`, `file` (required, file name on the node), `args`, `reboot` (char(1)), `shutdown`, `runWith` (245), `runWithArgs` (200), `protected`, `isEnabled`, `toReplicate`, `hide`, `beforeSoftware`, `os` (20), `timeout` (seconds), `returnCodes`, `packtype` (0 Normal, 1 Snapin Pack), `hash` (SHA-512 hex), `size`, `rerunLimit`, `anon3`.
- Associations: `hosts`, `storagegroups`. H.

**storagegroup**
- Fields: `id` ngID, `name` (required), `description`, `trustedcidrs`.
- Extras: allnodes, enablednodes, usedtasks, images, snapins. H.

**storagenode**
- Fields: `id` ngmID, `name`, `description`, `isMaster`, `storagegroupID`, `isEnabled`, `isGraphEnabled`, `path` (images root), `ftppath`, `snapinpath`, `sslpath`, `ip` (ngmHostname), `maxClients`, `user`, `pass` (never returned), `key` (never returned), `interface`, `bandwidth`, `webroot`, `sshport`, `ftpport`, `imagingBudget`, `tlsPin` (SO), `serveHttps`, `pullHttps`, `acceptUpload`.
- Required: ip, path, ftppath, user, pass.
- Since 1.7.2 a changed address, user or ports without a new password is refused. H.

**os, imagetype, imagepartitiontype**
- os: `id`, `name`, `description`, `family` (enum windows/linux/macos/other).
- imagetype and imagepartitiontype: `id`, `name`, `type` (the value). H.

**task** (`tasks`)
- **Fields:** `id`, `name`, `checkInTime`, `hostID`, `stateID`, `typeID`, `createdTime`, `createdBy`, `isForced`, `scheduledStartTime`, `pct` (zerofill int, an int on v1), `percent`, `bpm`, `timeElapsed`, `timeRemaining`, `dataCopied`, `dataTotal`, `storagegroupID`, `storagenodeID`, `shutdown` (char(1)), `passreset`, `isDebug`, `imageID`, `wol` (tinyint), `bypassbitlocker`, `diskselect`, `stateChangedTime`, `mac`, `multicastSessionID`, `linkMbps`, `firmwareFirst`, `bootIP`, `bootTime`, `secretsServed`.
- Progress and token fields are SO.
- Embedded: `image`, `host`, `type`, `state`, `storagenode`, `storagegroup` [golden one-task.json]. H.

**tasktype** (`taskTypes`): `id` ttID, `name`, `description`, `icon`, `kernel`, `kernelArgs`, `type` (enum fog/user), `isAdvanced`, `access` (enum both/host/group), `initrd`. H.

**taskstate**: `id`, `name`, `description`, `order`, `icon`. H.

**pxemenuoptions** (`pxeMenu`) [PXEMenuOptions.php:46-70]
- Fields: `id` pxeID, `name` (100, required), `description`, `params` (iPXE script), `default`, `regMenu`, `args` (250), `hotkey`, `keysequence`, `order`, `parent`, `submenu`, `winpeID` (FK `winpeMedia.wpmID`).
- Missing from the frozen OpenAPI fixture, which lags the code.
- `regMenu`: 0 Not Registered, 1 Registered, 2 All Hosts, 3 Debug, 4 Advanced, 5 Advanced Login Required, 6 Pending Registered, 7 Do not list [src/Managers/PXEMenuOptionsManager.php:40-52].
- H.

**ADPass storage** (see Key fact 8)
- No key of its own; stored as typed or as base64, and read back through `decodeStoredText()`. Legacy sealed values (`iv|cipher|key`, AES-256-CBC) are still decrypted [FosSecret.php:32-37; FOGBase.php:3215-3307].
- Both the legacy client and the agent use the same decoder [src/Client/HostnameChanger.php:45; src/Agent/DirectoryJoin.php:662].
- `ADUser` is sent to the legacy client as `DOMAIN\user` unless it already contains `\` or `@`.
- The REST create does **not** apply `FOG_AD_DEFAULT_*`; those only pre-fill the UI form [FOGPage.php:3525-3560].
- H.

---

## 4. Numeric IDs

**Task types** [commons/schema.php:1238-1332 and later steps; src/Items/TaskType.php:29-80]. H.

| ID | Name |
|---|---|
| 1 | Deploy |
| 2 | Capture |
| 3 | Debug |
| 4 | Memtest86+ |
| 5 | Test Disk |
| 6 | Disk Surface Test |
| 7 | Recover |
| 8 | Multi-Cast |
| 10 | Hardware Inventory |
| 11 | Password Reset |
| 12 | All Snapins |
| 13 | Single Snapin |
| 14 | Wake-Up |
| 15 | Deploy - Debug |
| 16 | Capture - Debug |
| 17 | Deploy - No Snapins |
| 18 | Fast Wipe |
| 19 | Normal Wipe |
| 20 | Full Wipe |
| 25 | Enroll Secure Boot Key |
| 26 | Enroll Secure Boot (TEST - force DB write) |
| 27 | Performance Test |
| 28 | Disk Diagnostics |
| 29 | Firmware Inventory |
| 30 | Firmware Update |
| 31 | Network Discovery |
| 32 | Secure Boot dbx Update |

IDs 9, 21, 22, 23 and 24 were deleted.

**Task states** [schema.php:1536-1544, ~5903; TaskState.php:69-268]: 1 Queued, 2 Checked In, 3 In-Progress, 4 Complete, 5 Cancelled, 6 Failed. "No Report" has an auto-increment ID, so look it up by name. "Queued" in code means states 0-2. H.

**OS** [schema.php:1070-1078,1569,1815,1889,2768,3111,4166,12217,12320-12332]: 1 Windows 2000/XP, 2 Windows Vista, 3 Windows 98, 4 Windows Other, 5 Windows 7, 6 Windows 8, 7 Windows 8.1, 8 Apple Mac OS, 9 Windows 10, 10 Windows 11, 11 Windows Server, 50 Linux, 51 Chromium OS, 99 Other. H.
- FOS treats 9, 10 and 11 as the `winmodern` class (family windows) [FOS funcs.sh:2697-2750]. H.

**Image types** (value) [schema.php:1133-1181,1791-1793,1871-1872]: 1 Single Disk - Resizable `n`; 2 Multiple Partition Image - Single Disk (Not Resizable) `mps`; 3 Multiple Partition Image - All Disks (Not Resizable) `mpa`; 4 Raw Image (Sector By Sector, DD, Slow) `dd`. H.

**Partition types** [schema.php:1966-1981]: 1 Everything `all`; 2 Partition Table and MBR only `mbr`; 3..12 "Partition 1..10 only" with values `1`..`10`. H.

**Image format** [ImageManagement.php:200-250]: 0 Partclone Gzip, 1 Partimage, 2 Partclone Gzip Split 200MiB, 3 Partclone Uncompressed, 4 Partclone Uncompressed Split 200MiB, 5 Partclone Zstd (UI default), 6 Partclone Zstd Split 200MiB. H.

---

## 5. Recipes (v1, Bearer token; the base URL is `https://fog.example.org/fog/api/v1`)

Common headers: `Authorization: Bearer fog_...`, `Accept: application/json`, `Content-Type: application/json`. Add `Idempotency-Key: <uuid>` on POSTs.

**(a) Find a host by MAC.** Normalize the MAC to lowercase `aa:bb:cc:dd:ee:ff` first.
- Exact match (recommended): `GET /macaddressassociation?filter=mac%3Daa%3Abb%3Acc%3Add%3Aee%3Aff`. Read `data[0].hostID`, and check `pending == false`. Then `GET /host/{hostID}`. H.
- Compact form: `GET /macaddressassociation/ids/mac=aa:bb:cc:dd:ee:ff/hostID` returns `{"data":[12]}`. M: I took this route shape from the route table and did not exercise it.
- Fuzzy: `GET /host/search/aa:bb:cc:dd:ee:ff` does a substring match on MAC, name or id. Names containing `_api` are dropped [Route.php:10551-10770]. H.
- Note that `host` has no `primac` filter key: filter keys are database fields only [Route.php:3014-3024]. H.

**(b) Register a host with a MAC and assign an image.**
```http
POST /host
{"name":"PC-0042","description":"NTLike","macs":["aa:bb:cc:dd:ee:ff"],"imageID":7,
 "useAD":"1","ADDomain":"corp.example.org",
 "ADOU":"OU=Workstations,DC=corp,DC=example,DC=org",
 "ADUser":"svc-join","ADPass":"<base64(UTF-8 password)>","enforce":true}
```
- Success: `201`, `Location: /fog/api/v1/host/<id>`, body is the host.
- Errors: duplicate name or MAC → `409 resource.duplicate`; missing name → `422 validation.required`.
- To change the image later: `PUT /host/{id} {"imageID":8}`.
- H.

**Create an image definition first:**
```http
POST /image
{"name":"W11-24H2-NTLike","path":"W11-24H2-NTLike","osID":10,"imageTypeID":1,
 "imagePartitionTypeID":1,"format":"5","compress":6,"isEnabled":true,"toReplicate":true,
 "storagegroups":[1]}
```
H for the field names. M for whether a JSON boolean is accepted on v1 for `isEnabled`/`toReplicate`; they are tinyint(1), so v1 treats them as booleans.

**(c) Capture and deploy.**
```http
POST /host/{id}/task  {"taskTypeID":2,"taskName":"NTLike capture","shutdown":false,"debug":false,"wol":true}
POST /host/{id}/task  {"taskTypeID":1,"taskName":"NTLike deploy","shutdown":false,"debug":false,"wol":true,"deploySnapins":true}
```
- Both return `201 {"tasks":[{"id":123,"url":"/fog/api/v1/task/123"}]}`.
- Request schema [OpenAPI.php:4918-4996; Route.php:12974-13188]:
  - required `taskTypeID`; optional `taskName`, `shutdown` (default false), `debug` (false), `wol` (**default 1**)
  - `deploySnapins`: `true` = all of the host's snapins, a number = one snapin ID, otherwise none
  - `snapinAbortOnFailure`, `cancelSnapins`, `passreset`, `sessionjoin`
  - `firmwareFirst` 0/1 (Deploy only; needs `tasktype.30`)
  - group only: `imageID` (a host task and a scheduled host task ignore it and use the host's image: `PUT /host/{id} {"imageID"}` first; run on 1.8.1), `conflicts` (`exclude`|`replace`; `replace` needs `task.task`), `splitByStorageGroup` (bool)
  - H.
- Pre-checks, because failures come back as a redacted 500:
  - the host has `imageID`;
  - the image is valid and enabled ("Image is not valid" / "Image is not enabled" [Host.php:~1998-2001]);
  - the host has no active task ("Host is already a member of an active task" [Host.php:~1895]).
  - H.
- Capturing into a `protected` image: not verified, see the Uncertain section.

**(d) Group deploy.**
- `POST /group/{gid}/task {"taskTypeID":1,"conflicts":"exclude","wol":true}` for unicast to every member.
- `{"taskTypeID":8,"splitByStorageGroup":true}` for multicast. Without `splitByStorageGroup`, hosts spanning several storage groups give 400 naming the groups. A busy port lock gives 503 `server.busy` with `Retry-After: 1` [Route.php:13154-13178]. H.
- Membership: `POST /groupassociation {"hostID":12,"groupID":3}` is additive. `PUT /host/12 {"groups":[3]}` **replaces** that host's groups. Avoid `PUT /group/{id}` with `hosts`, `snapins`, `printers` or `modules` unless a full replace is intended.

**(e) Cancel.**
- `DELETE /host/{id}/cancel` cancels the host's queued or in-progress task. `DELETE /task/{taskID}/cancel` cancels one task. `DELETE /group/{id}/cancel` cancels the members' tasks.
- 200 on success (placeholder body); **409** when nothing is active; 404 if the object does not exist [Route.php:14236-14364]. H.

**(f) Poll progress.**
- `GET /task/{id}` returns `stateID` (1 → 2 → 3 → 4, or 5/6), `pct` (int), `percent` (text), `bpm`, `timeElapsed`, `timeRemaining`, `dataCopied`, `dataTotal` [ADR 0050:418-421]. All active tasks: `GET /task/current`.
- Push alternative: a webhook (`POST /webhook`; endpoint fields `name`, `url`, `events`, `enabled` [src/Items/WebhookEndpoint.php:47-60]) for `task.completed|task.failed|task.canceled`. Verify `X-FOG-Signature`.
- H. The webhook create body is M: I did not trace the handler.

**Unversioned equivalents:** the same paths without `api/v1`. Create returns 200; task create returns 200 with an empty body, so find the task with `GET /fog/task/list/hostID=12&stateID=1,2,3`.

---

## 6. PXE/iPXE and WinPE

- **wimboot is shipped.**
  - File: `service/ipxe/wimboot`, 76064 bytes, `file` reports "bzImage, version v2.9.0", sha256 `5f067ccd...e8e3`.
  - It is an x86-64 PE (machine 0x8664) whose Authenticode table carries **Microsoft UEFI CA 2011 and 2023** signatures (I parsed the PE header). The release notes call it "countersigned for Secure Boot (#2937)".
  - The WinPE entry is hidden on ARM, on 32-bit UEFI and when the media is incomplete [IpxeBootMenu.php:4511-4535; release notes 1.8.0:86-93].
  - H.
- **WinPE media.**
  - Table `winpeMedia` (`wpmID, wpmName` unique, `wpmDescription`, `wpm{Bcd,Sdi,Wim}SHA256/Size`, `wpmCreatedTime/By`); `pxeMenu.pxeWinpeID` is a foreign key with ON DELETE RESTRICT [commons/schema-named.php:338-409].
  - Files live at `<FOG_BASE_DIR>/winpe/<id>/{bcd,boot.sdi,boot.wim}`, default `/opt/fog/winpe` [WinpeStore.php:22-110]. The installer creates the directory [lib/common/functions.sh:4190-4204].
  - The web server aliases `${WEB_root}service/ipxe/winpe/` to that directory (nginx 17283-17632, Apache 17795-17878); the upload body limit is 3000 MiB (17754).
  - Magic-byte checks: BCD `regf`, SDI `$SDI0001`, WIM `MSWIM\0\0\0`.
  - Upload goes through the web page only (`src/Pages/WinpeManagement.php`, node `winpe`; form fields `winpe` (name), `description`, files `winpebcd`, `winpesdi`, `winpewim`; permission `winpe.create`). There is no REST class [Authorization.php:865-868].
  - Site nodes mirror the media.
  - H.
- **Native entry: FOG writes the script.**
  - `POST /pxemenuoptions {"name":"ntlike.winpe","description":"NTLike WinPE","regMenu":2,"winpeID":3}`. When `winpeID` is set, `params` is ignored.
  - FOG renders [IpxeBootMenu.php:4033-4065]:
    ```
    kernel <proto>://<web>/fog/service/ipxe/wimboot
    initrd <proto>://<web>/fog/service/ipxe/winpe/3/bcd BCD
    initrd <proto>://<web>/fog/service/ipxe/winpe/3/boot.sdi boot.sdi
    initrd <proto>://<web>/fog/service/ipxe/winpe/3/boot.wim boot.wim
    boot || goto MENU
    ```
  - The URL base here is the literal `/fog/service` [IpxeBootMenu.php:1120-1121].
  - Validation: `winpeID` must name an existing media row; blank, 0 or null become NULL; a submenu cannot be WinPE; errors are 400 [PXEMenuOptions.php:452-500].
  - H (M that REST create accepts `winpeID`: it is a database field, but the frozen fixture predates it).
- **Custom entry (files on any HTTP server).**
  - Script variables set by FOG [IpxeBootMenu.php:925-935]: `${fog-ip}`, `${fog-webroot}` (bare, e.g. `fog`), `${boot-url}` = `<proto>://${fog-ip}/${fog-webroot}`. FOG also sets `${storage-ip}` and `${arch}` (1160-1165, 1383).
  - Example `params`:
    ```
    kernel ${boot-url}/service/ipxe/wimboot
    initrd http://deploy.example.org/ntlike/pe/BCD BCD
    initrd http://deploy.example.org/ntlike/pe/boot.sdi boot.sdi
    initrd http://deploy.example.org/ntlike/pe/boot.wim boot.wim
    boot || goto MENU
    ```
  - FOG appends `param sysuuid ${uuid}`, `param sysserial ${serial}`, `param mbserial ${board-serial}`, `param caseasset ${asset}`, memserial lines and `goto bootme` [IpxeBootMenu.php:4066-4130], which is why the script must end with `boot`.
  - The checker returns errors for duplicate labels and warnings for gotos to unknown labels and for `http://` to FOG's own `/service/ipxe/`. `MENU` and `bootme` are builder labels, so `goto MENU` is valid. Item names may not be reserved labels (`MENU`, `bootme`, `console_set`, `alt_console`, `get_console`, `fog.back`, `fog.memtest.efi`, `sbenrollfail`) [IpxeScriptCheck.php:43-86,130-330].
  - H.
- **wimboot behaviour** [WB main.c:62-75,440-460; efifile.c:40-56,94-122,228-250; cmdline.c:36-130; wim.c:182-187]:
  - If bootmgr is not supplied it is extracted from the WIM: BIOS `\Windows\Boot\PXE\bootmgr.exe`; UEFI `\Windows\Boot\EFI\bootmgfw.efi` and `\Windows\Boot\EFI_EX\bootmgfw_EX.efi`.
  - BCD and boot.sdi are extracted from `\Windows\Boot\DVD\{PCAT|EFI}\` and `\sms\boot\boot.sdi`.
  - On UEFI the BCD is patched `.exe` → `.efi` unless `rawbcd` is given.
  - Options: `rawbcd`, `rawwim`, `gui`, `linear`, `quiet`, `pause[=quiet]`, `index=N`, `initrdfile`.
  - The internal WIM reader supports LZX and XPRESS only, so keep boot.wim at `/Compress:max` or `fast`.
  - H for the source facts. M for whether a given boot.wim contains BCD and boot.sdi.

---

## 7. Snapins
- **UI templates** [SnapinManagement.php:47-75,174-245]:
  - Normal snapin (runWith / runWithArgs / args):
    - MSI: `msiexec.exe` `/i` `/quiet`
    - Batch: `cmd.exe /c`
    - Bash: `/bin/bash`
    - VB Script: `cscript.exe`
    - PowerShell: `powershell.exe -ExecutionPolicy Bypass -NoProfile -File`
    - PowerShell x64: `"%SYSTEMROOT%\sysnative\windowspowershell\v1.0\powershell.exe"` with the same args
    - Mono: `mono`
    - Chocolatey: `%ProgramData%\chocolatey\bin\choco.exe install -y -r --no-progress`
  - Pack templates (runWith / runWithArgs):
    - MSI: `msiexec.exe`, `/i "[FOG_SNAPIN_PATH]\MyMSI.msi"`
    - MSI + MST: `msiexec.exe`, `/i "[FOG_SNAPIN_PATH]\MyMST.mst"`
    - Batch: `cmd.exe`, `/c "[FOG_SNAPIN_PATH]\MyScript.bat"`
    - Bash: `/bin/bash`, `"[FOG_SNAPIN_PATH]/MyScript.sh"`
    - VB Script: `cscript.exe`, `"[FOG_SNAPIN_PATH]\MyScript.vbs"`
    - PowerShell: `powershell.exe`, `-ExecutionPolicy Bypass -NoProfile -File "[FOG_SNAPIN_PATH]\MyScript.ps1"` (x64 variant via `%WINDIR%\sysnative\...`)
    - EXE: `[FOG_SNAPIN_PATH]\MyFile.exe`
    - Mono: `mono`, `"[FOG_SNAPIN_PATH]/MyFile.exe"`
    - Chocolatey offline: `install MyPackage --source="[FOG_SNAPIN_PATH]" -y -r --no-progress`
  - H.
- **How the legacy client runs a snapin** [FC SnapinClient.cs:76-296]:
  - Downloads `/service/snapins.file.php?mac=<macs>&taskid=<id>` to `<Settings.Location>\tmp\<file>`.
  - Refuses an empty hash; compares SHA-512 case-insensitively.
  - Normal snapin command: `FileName = runWith`, `Arguments = "<runWithArgs> \"<file path>\" <args>"`; with no runWith, the file itself is executed.
  - Pack: FastZip extraction (CodePage 850) to `<Settings.Location>\tmp\<snapin name>`; `[FOG_SNAPIN_PATH]` is replaced in runWith and runWithArgs; `args` is ignored.
  - Environment: `FOG_URL`, `FOG_SNAPIN_TASK_ID`, `FOG_MAC_ADDRESSES`. `timeout` > 0 kills the process after that many seconds.
  - The exit code is reported to `/service/snapins.checkin.php?taskid=&exitcode=`. `reboot`/`shutdown` actions follow.
  - H.
- **Upload with create** (multipart, `POST /snapin/createwithfile`) [Snapin.php:517-660; Route.php:13936-13981]:
  - Fields: `snapin` (name), `description`, `packtype` (0 or 1), `rw`, `rwa`, `args`, `storagegroup` (default lowest ID), `snapinfileexist` (reuse an existing file), `isEnabled`, `toReplicate`, `isHidden`, `beforeSoftware` (**presence = 1**), `os`, `timeout`, `action` (`reboot`|`shutdown`), `returnCodes`, `rerunLimit`; file `snapinfile`.
  - The server computes SHA-512 and size and SFTPs the file to the group's master node.
  - Responses: 201; 409 `resource.duplicate` if another snapin names the file; 400/500 otherwise.
  - H.
- **Other routes.**
  - `POST /storagegroup/{id}/uploadsnapinfiles` (`snapinfiles[]`) is transport only → 204 [Snapin.php:1100-1260]. The hash is filled later by the FOGSnapinHash service (default interval 1800 s) [src/Service/SnapinHash.php:46-95].
  - A JSON `POST /snapin` without a file leaves the hash empty until then, and the client refuses to run it.
  - Assign to a host: `POST /snapinassociation {"hostID","snapinID"}` (additive), or `PUT /host/{id} {"snapins":[...]}` (replace).
  - H.

---

## 8. Windows-side clients and domain join

### 8.1 Legacy FOG Client 0.13.0 (FC)
- **MSI properties** [MSI/Product.wxs:69-73,92-93; Dialog_Config.wxs:31-42; SetupHelper/GenericSetup.cs:45-50,90-116]:
  - `WEBADDRESS` (default `fogserver`, a host name only), `WEBROOT` (default `/fog`), `HTTPS` (checkbox, no default; `"1"` gives https://), `USETRAY` (default `1`), `ROOTLOG` (default `1`: log at the filesystem root, otherwise in the install directory).
  - The server address becomes `http(s)://WEBADDRESS+WEBROOT`.
  - Settings are written to `<INSTALLDIR>\settings.json` with keys `HTTPS, Tray, Server, WebRoot, Version, Company("FOG"), RootLog`.
  - Silent example: `msiexec /i FOGService.msi /quiet WEBADDRESS=fog.example.org WEBROOT=/fog HTTPS=1 USETRAY=0`.
  - H.
- **Install and service** [MSI/Files.wxs:25-98; MSI.wixproj:5; CustomAction.cs:43-66,151-168; GenericSetup.cs:53-88]:
  - Install directory: `ProgramFilesFolder\FOG`. The MSI is x86, so this is `C:\Program Files (x86)\FOG` on x64.
  - Service `FOGService`: auto start, `DelayedAutoStart="yes"`, restart on failure.
  - `ServiceControl` has no `Start`, so the **MSI does not start it**.
  - The `InstallCert` custom action (`Return="check"`) downloads `/management/other/ca.cert.der` and pins it in LocalMachine\Root. The **install fails if the server is unreachable**.
  - The MSI also installs the "FOG Project CA" and refuses to run while the legacy `{91C5D423-B6AB-4EAB-8F17-2BB3AE162CA1}` is installed.
  - UpgradeCode `1CCFDEAF-53E9-43AC-AE18-F9F86CEFA4EA`.
  - H.
- **Modules** (`Modules/`): AutoLogOut, DisplayManager, HostnameChanger, PowerManagement, PrinterManager (+ DefaultPrinterManager), SnapinClient, TaskReboot, UserTracker. H.
- **Rename and join** [Modules/HostnameChanger/HostnameChanger.cs:56-136; Windows/WindowsHostName.cs:50,82,103-183,222-256]:
  - Requires an encrypted response.
  - Product key activation runs first.
  - If `enforce` is false and a user is logged in, it delays.
  - Rename: `SetComputerNameEx(ComputerNamePhysicalDnsHostname)`. A domain-bound machine uses `NetRenameMachineInDomain`, and a machine in the wrong domain is unjoined first.
  - Join: `NetJoinDomain(null, ADDom, ADOU, ADUser, ADPass, NETSETUP_JOIN_DOMAIN|NETSETUP_ACCT_CREATE[|NETSETUP_JOIN_WITH_NEW_NAME])`. On 2224 it retries without ACCT_CREATE; on 2, 50 or 1355 it retries without the OU.
  - It then reboots with a delay.
  - H.
- **Host identification.**
  - The client sends `mac=<MAC list>` (for example on `/service/snapins.file.php`, `/management/index.php?sub=requestClientInfo`).
  - The server splits on `|`, ignores invalid or filtered MACs, and matches only non-pending `hostMAC` rows (primary preferred) [SRV FOGBase.php:1049-1115,3513-3560; HostManager getHostByMacAddresses].
  - Since 1.8.0, `register.php` adds MACs to a pending host as pending; it no longer takes over the host [release notes 1.8.0:430-455].
  - H. The client-side MAC list format comes from the Zazzles.dll binary and is unverified.
- **Sysprep workflow (community practice only).**
  - Disable `FOGService` before sysprep. Re-enable it in `C:\Windows\Setup\Scripts\SetupComplete.cmd` with `sc config FOGService start= auto` (or `delayed-auto`), then `net start FOGService` or a reboot.
  - Reason given: a running service checks in with the reference machine's MACs and may rename it.
  - Sources: forum threads (content summarised by WebSearch; I did not read them): https://forums.fogproject.org/post/83611, https://forums.fogproject.org/post/83617, https://forums.fogproject.org/post/83609, https://forums.fogproject.org/post/83624, https://forums.fogproject.org/post/12432, https://forums.fogproject.org/post/148992. M.
  - Microsoft (web, older doc): in Windows 8, `SetupComplete.cmd` is disabled when an OEM product key is used; current status unknown. https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/add-a-custom-script-to-windows-setup. L.

### 8.2 FOG Agent (recommended by server 1.8; FA)
- **Server UI** [ClientManagement.php:101-157,181]: "The agent replaces the FOG Client. Installing it removes the legacy client." Silent install command: `msiexec /i fog-agent-<version>-x64.msi /qn SERVER=<proto>://<ip>/fog CAFINGERPRINT=<fingerprint> TOKEN=<token> /l*v C:\fog-agent-install.log`. Do **not** prefix the path with `.\` (msiexec exits 1619). H.
- **MSI** [build/msi/fog-agent.wxs:38-152]:
  - Public properties: `SERVER`, `CA` (path to a PEM or DER CA), `TOKEN`, `CAFINGERPRINT`, `WEBADDRESS`/`WEBROOT` (used only when `SERVER` is absent: `SERVER=https://[WEBADDRESS][WEBROOT]`).
  - Install path: `ProgramFiles64Folder\FOG\fog-agent.exe`.
  - Service `fog-agent` ("FOG Agent"), started at install.
  - The deferred SYSTEM custom action runs `setup --server --ca --ca-fingerprint --token` with `Return="check"`.
  - The legacy client is removed as a related product.
  - UpgradeCode `7f0c4b3e-2f6a-4d1b-9c8e-5a1d2e3f4b6c`.
  - H.
- **State and logs.** `%ProgramData%\FOG\agent` holds `key.pem` (EC P-256) and `cert.pem`; the log is `C:\ProgramData\FOG\fog-agent.log` [internal/enroll/paths_windows.go:11-13; internal/enroll/state.go:29-31; docs/install-windows.md:233-242]. H.
- **Trust bootstrap.**
  - With `CAFINGERPRINT` and no `CA`, setup probes the server to fetch and compare the CA, so the server **must be reachable at install time** or the MSI fails [cmd/fog-agent/main.go:265-318; caprobe.go:120-157]. H.
  - With a `CA` file no probe is needed. An unreachable server at enrollment "is not an install failure: the token is kept and the service keeps trying" [docs/install-windows.md:141-150]. M: documented, not traced.
- **Sysprep.**
  - The agent does nothing until `HKLM\SYSTEM\Setup\State\ImageState` is `IMAGE_STATE_COMPLETE` or absent, polling every 30 s. Audit mode never enrolls [cmd/fog-agent/setupstate.go:8-54; setupstate_windows.go:11-30]. H.
  - The docs say this applies from v0.1.23; older versions need the service disabled and started from SetupComplete.cmd [docs/install-windows.md:161-173]. M.
- **Clones.**
  - On every start the agent compares the SMBIOS identity (UUID, system serial, board serial, asset tag) with the one its key was made for. On a mismatch it discards the key and certificate and re-enrolls. The server finds the host by SMBIOS, then by MAC.
  - For machines with empty or duplicate SMBIOS identities, delete `key.pem` and `cert.pem` before capture [docs/install-windows.md:177-193].
  - M (H for the server-side MAC/SMBIOS resolution in SRV src/Agent/Enrollment.php:401-441).
- **Approval** [SRV src/Agent/Enrollment.php:222-292,565-640,675-700]:
  - A token, or a FOG deploy within `FOG_AGENT_ENROLL_DEPLOY_WINDOW` hours, auto-approves.
  - Identity conflicts and removed seats always need an admin click.
  - An unknown machine with MACs gets a pending host (`agent-<fp8>` or its own name, `enforce` 0).
  - H.
- **Enrollment tokens** [SRV Route.php:6808-6860; src/Agent/Token.php:41-100]:
  - `POST /fog/api/v1/agent/token {"name":"ntlike-2027Q1","uses":-1,"expires":"2027-03-31 23:59:59"}` returns `{"id","name","token":"<48 hex>","expires","msg":"success"}`. The token is shown once.
  - `uses` ≥ 1, or -1 for unlimited; `expires` is required and must be in the future.
  - Requires `host.create`, and for scoped tokens the explicit scope `agent.enroll`.
  - H.
- **Domain join (agent design).** The join credential is sent only in the poll response to a host that is not yet joined and has a desired domain, held in memory only. Offline domain join (djoin) is deferred to a "v2" [FA docs/design/0009-directory-membership.md:299-330]. M (design doc).

### 8.3 FOS behaviour after a deploy
- With `FOG_CHANGE_HOSTNAME_EARLY` (default **1**), the boot argument is `hostearly=1` [schema.php:1049-1052; src/Boot/BootMenuBase.php:1007].
- FOS then edits the offline SYSTEM hive keys `ControlSet001|CurrentControlSet\Control\ComputerName\{ActiveComputerName,ComputerName}\ComputerName` and `Services\Tcpip\Parameters\{Hostname,NV Hostname}` with `reged`. It does not touch unattend.xml [FOS funcs.sh:2385-2460].
- H.

---

## 9. 1.8-specific changes that matter to an external client
- **HTTPS** is required for credentials on `/api/v1` (#2922); session cookies over HTTP are refused (#3025) [release notes 1.8.0:147-211]. H.
- **`POST /group/join`** validates `names`. **`PUT /{class}/join`** returns 404 if a matched row was deleted. A duplicate on an upsert now gives 409, not 500 [1.8.0:213-330]. H.
- **Creates never merge** into an existing host, group or node; a unique clash gives a failure or 409 (#2928) [1.8.0:401-428]. H.
- **Snapin uploads** no longer overwrite another snapin's file (409) [1.8.0:352-400]. H.
- **A scope miss names the needed scope** in `WWW-Authenticate` [1.8.0:228-257]. Opening a user page no longer creates a legacy token [1.8.0:221-226]. H.
- **WinPE media and wimboot**, and the boot-menu reorganisation in 1.8.1 (API Tokens, Webhooks and API Documentation under Administration > API; iPXE Menu and WinPE Boot Media under Imaging > Boot) [1.8.0:86-93; 1.8.1 notes]. H.
- **Post-download scripts** moved to `/opt/fog/fos-scripts/<groupID>/postdownload/`. They are edited with the "Post Download" editor (`postdownload.edit`) or by root, limited to 1000 files, 16 MiB per file and 64 MiB per tree, and served by `service/fosscripts.php` **without a token**. I found no REST class for them [docs/adr/0047-*:30-110]. H.
- **PKI plan** (`CONTEXT-new-pki-plan.md:1-65`): tiered Root, Secure Boot Intermediate, Web TLS Intermediate (RFC 1918 name constraints) and a Client Comm leaf. The legacy `ca.cert.der` trust is preserved, so already-deployed clients need no change. Bring-your-own CA is configured via `.fogsettings`. M: this is a plan document.

### 9.1 Registration plugins and shared docks (checked on a local 1.8.1 server)
- **External plugins** live in `FOG_BASE_DIR/plugins` (`/opt/fog/plugins`). Their files are linked under the web root, so anything that is not `.php` is served to everybody. Caches to delete after an install: `pluginsrc.*.json`, `srcmap.*.json`, `filelist.*.json`.
- **Activation**: `FOG_PLUGINSYS_ENABLED` = 1, then `POST /plugin/{id}/install`; `PUT /plugin/{id}` with `state` 0 stops it.
- **`HOST_REGISTER`** fires after the host is saved and before `_deployHost` creates the task, with the host's current name and image.
- **`FOG_HOST_IDENTIFY_SMBIOS`**: `off`, `log` (default), `enforce`, `register`. With `register`, a new PC behind a known dock gets a host with a synthetic `02:…` address; its real addresses are not stored. FOS must have posted `service/inventory.php` for the first PC.
- **`macaddressassociation`** rows carry `imageIgnore` and `clientIgnore`, writable with `PUT`. To change the primary address, clear the old one first.
- **`PUT /group/{id}`** with `imageID` answers 422 while one member has a task in progress.
- **FOS** only reports interfaces that have a link: a built-in card without a cable is unknown to FOG.

---

## 10. Suggested NTLike integration flow (derived, not from FOG docs)
1. **Connection settings:** base URL, Bearer token, pinned root SHA-256. Probe with `GET /fog/api/v1/system/info` (public), then `GET /fog/api/v1/whoami`.
2. **Capture flow:** `POST /image` → `POST /host` (or find by MAC) → `PUT /host/{id} {"imageID"}` → `POST /host/{id}/task {"taskTypeID":2}` → poll or webhook.
3. **Deploy flow:** the same, with `taskTypeID` 1 or 17; for a group, use `group/{id}/task` with 1 or 8.
4. **Domain join:**
   - After a FOG deploy, set `useAD` and the AD fields on the host (ADPass in base64). The legacy client is vouched by the 24 h deploy window; the agent is approved by the deploy window or a TOKEN.
   - For WDS or USB deploys, prefer unattend `UnattendedJoin`, or the fog-agent with a TOKEN installed at SetupComplete or FirstLogon.
5. **WinPE route:** build boot.wim, BCD and boot.sdi. Either upload them through the FOG UI and create a `pxemenuoptions` row with `winpeID` via REST, or host them yourself and create a `params` entry.

---

## Uncertain / unverified
- docs.fogproject.org and ipxe.org could not be fetched (DNS refused in this session), so nothing was cross-checked against official FOG or wimboot docs.
- The OpenAPI fixture `tests/fixtures/openapi-unversioned.json.gz` is labelled `1.6.0-unversioned-frozen-test` and lags the code (for example it lacks `pxemenuoptions.winpeID` and `host.hardwareModelID`). Field lists come from `src/Items/*.php`.
- **v1 boolean input:** a JSON `true` for char(1) `useAD` is unverified; send `"1"`. A JSON boolean for tinyint(1) fields is per ADR 0050.
- **The `ids` route** `/{class}/ids/{where}/{getField}` and the 200-vs-201 behaviour on a task create that converts an existing snapin task are unverified (M).
- **Capturing into a `protected` image** is not traced.
- **Group edit with `snapins`, `printers` or `modules`:** the full-replace behaviour comes from my earlier reading of `Route.php:11375-11605`. The exact scope (group only, or the member hosts) is M.
- **Legacy client internals** are in the Zazzles.dll binary, not in source: MAC list formatting, `Settings.Location`, the log file name and location when `ROOTLOG=1`, and the encryption handshake.
- **Sysprep and the legacy client:** community practice only, and I did not read the forum posts themselves. The SetupComplete.cmd OEM-key rule is documented for Windows 8 only.
- **FOS early hostname change vs. sysprep:** whether specialize overrides FOS's offline registry rename on a generalized image is unverified. Test it, or rename via the client or agent.
- **fog-agent claims:** the docs' "from v0.1.23" (ImageState) and "before v0.1.7" (clone check) are not tied to tags (a shallow clone has none). The latest agent release version is unknown; SRV notes mention fog-agent 0.1.45 (1.7.2 notes).
- Whether a host created by token enrollment stays `pending` and needs approval under Hosts > Pending is not verified.
- **WinPE under Secure Boot through FOG's iPXE chain** (shim and iPXE signing) is not covered. HTTPS `initrd` from a non-FOG server depends on which CAs iPXE trusts (unknown).
- **wimboot compression:** that wimboot's reader handles only LZX and XPRESS is verified from source. Whether Windows bootmgr would accept an LZMS boot.wim is unverified.
- **`FOG_API_ENABLED` on upgraded servers:** defaults to on for new rows only (`INSERT IGNORE`). I did not verify the historical value on old installs.
- **Scripted WinPE upload** through the UI (session plus CSRF, multipart) would work in principle but is not an API contract; treat it as fragile.
- **OpenAPI version:** `OpenAPI.php:117` emits 3.0.3, while an internal review note mentions regenerating "with a 3.1-capable generator" (#2816). Trust the code.
- **Memory:** I used none. Nothing in the clones' CLAUDE.md files was followed.

### Sources (web)
- https://raw.githubusercontent.com/ipxe/wimboot/master/README.md (points to https://ipxe.org/wimboot, which was not reachable)
- https://raw.githubusercontent.com/ipxe/wimboot/v2.9.0/src/main.c, `efifile.c`, `cmdline.c`, `wim.c`, `wim.h`
- https://raw.githubusercontent.com/FOGProject/fos/master/Buildroot/board/FOG/FOS/rootfs_overlay/usr/share/fog/lib/funcs.sh
- https://github.com/FOGProject/fog-agent (cloned to `/home/user/research-src/fog-agent`)
- Forum posts (community, from WebSearch): https://forums.fogproject.org/post/83611, https://forums.fogproject.org/post/83617, https://forums.fogproject.org/post/83609, https://forums.fogproject.org/post/83624, https://forums.fogproject.org/post/12432, https://forums.fogproject.org/post/148992, https://forums.fogproject.org/post/149009
- Microsoft: https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/add-a-custom-script-to-windows-setup ; https://learn.microsoft.com/en-us/previous-versions/windows/it-pro/windows-8.1-and-8/dn236875(v=win.10) (Windows 8 OEM-key note, attribution L)

### Possible memory items for the main session
All learned this session from repository files, not from memory:
- The FOG 1.8 server recommends the fog-agent over the legacy client (source: SRV `ClientManagement.php:101`).
- `/api/v1` requires HTTPS for credentials (source: SRV `Route.php:1738-1781`).
- WebFetch cannot reach docs.fogproject.org or ipxe.org in this environment, but raw.githubusercontent.com is reachable with curl.
