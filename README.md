# 🛡️ Sanctum GeoIP

**Global intelligence. Local processing. Zero per-lookup fees.**

Sanctum GeoIP is a self-hosted REST API that turns public IPv4 and IPv6 addresses into approximate locations and network ownership data. It runs on **.NET 11 and C# 15** and reads MaxMind GeoLite2 City and ASN databases locally. The IPs you look up stay off MaxMind’s servers.

[Quick start](#quick-start) · [API](#api) · [Docker](#docker) · [Publish an image](#publish-to-a-private-registry) · [Troubleshooting](#troubleshooting) · [ADHD Homelab](https://adhdhomelab.com/)

> **Public repository, private API.** Anyone can run their own instance. My Neon Sanctum setup uses [TSDProxy](https://almeidapaulopt.github.io/tsdproxy/) to provide HTTPS inside my tailnet. There’s no public demo. Localhost links refer to your own development machine.

## Why Sanctum GeoIP?

I wanted a map on my Home Assistant dashboard showing where Suricata alerts were coming from. Then I noticed that one IP address accounted for **2,020 anomaly events**. Looking up the same address 2,020 times seemed like a spectacular waste of effort.

So naturally, a dashboard project turned into writing a .NET API. Welcome to [ADHDHomelab.com](https://adhdhomelab.com/).

**Sanctum** comes from **Neon Sanctum**, the name of my homelab and a nod to Doctor Strange’s Sanctum Sanctorum. My OPNsense firewall is **Sanctum Shield**. The firewall watches the perimeter, and **GeoIP** adds geographic context to the IP addresses it sees.

## What you get

- **Local lookups** for country, region, city, coordinates, accuracy radius, time zone, autonomous system number (ASN) and network organization, where available.
- **Batch requests** with duplicate removal and up to 500 input addresses by default.
- **Two cache layers** with an in-memory LRU cache and optional Valkey or Redis. If the shared cache goes offline, local lookups continue.
- **Automatic database updates** with separate cache keys for each database build.
- **Bearer authentication**, a public readiness endpoint and authenticated cache statistics.
- **Interactive Scalar documentation** and a [REST Client request collection](Sanctum.http) for local development.

## Quick start

Install the [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) and get a [MaxMind GeoLite account](https://www.maxmind.com/en/geolite2/signup) with a download license key. Run these commands from the folder containing `Sanctum.csproj`.

### 1. Configure your credentials

Copy [`.env.example`](.env.example) to `.env`. In PowerShell, use `Copy-Item .env.example .env`. In Bash, use `cp .env.example .env`. If you’re upgrading, preserve your credentials and remove any old image or proxy overrides after moving those settings into `compose.yaml`.

| Setting | What to enter |
| --- | --- |
| `MAXMIND_ACCOUNT_ID` | Your MaxMind account number |
| `MAXMIND_LICENSE_KEY` | A MaxMind license key for database downloads |
| `GEOIP_API_TOKEN` | A separate random secret you generate for callers of your API |

Generate the API token with `openssl rand -hex 32` or a password manager. The API requires at least 32 characters. Keep your `.env`, downloaded databases and tokens out of Git.

### 2. Start the API

```sh
dotnet run --launch-profile Sanctum
```

Alternatively, open the project folder in VS Code with the C# extension installed and press **F5** using **Sanctum GeoIP + Scalar**. Choose one launch method so the two processes don’t compete for the same port.

Open [Scalar](http://127.0.0.1:5087/scalar/v1) and run [GET /health](http://127.0.0.1:5087/health). On the first run, the local updater downloads both databases into `./databases`. A temporary **503** with `{"ready":false}` is expected. Once both files are ready, open Scalar’s authentication panel and paste the raw API token without the `Bearer` prefix.

### 3. Try a batch

In Scalar, select **POST /lookup/batch** and send this body.

```json
{
  "ips": ["8.8.8.8", "1.1.1.1", "8.8.8.8"]
}
```

Expect `requested` to be **3** and `count` to be **2**. Repeat the request and check **GET /stats**. Each address has separate City and ASN cache entries, so two cached IPs can produce four memory hits.

## API

The development base URL is `http://127.0.0.1:5087`. For protected routes, send `Authorization: Bearer <GEOIP_API_TOKEN>`. Never send the MaxMind license key to these routes.

| Method | Path | Auth | Purpose |
| --- | --- | --- | --- |
| GET | `/health` | No token | Check database readiness |
| GET | `/lookup/{ip}` | Bearer | Look up one public IP |
| POST | `/lookup/batch` | Bearer | Return one result per unique normalized IP |
| GET | `/stats` | Bearer | Inspect cache hits, latency, database ages and reload errors |

The [OpenAPI contract](openapi.json) is also available at [`/openapi/v1.json`](http://127.0.0.1:5087/openapi/v1.json) during local development. Scalar and the OpenAPI endpoint are excluded from Release builds.

For a terminal lookup, set `GEOIP_API_TOKEN` in your shell first. The application’s `.env` loader does not populate your terminal environment.

```bash
curl -fsS http://127.0.0.1:5087/lookup/8.8.8.8 \
  -H "Authorization: Bearer ${GEOIP_API_TOKEN}"
```

**Reading the response:** `found` means at least one database had a record. Individual fields can still be null. Use `country_code` for grouping, `asn` and `organization` for network context, and `accuracy_km` alongside coordinates. Skip map markers with missing coordinates.

## Example workflow for Home Assistant

1. Read recent Suricata events from InfluxDB with n8n.
2. Collect public addresses, filter out private IPs and submit batches to Sanctum GeoIP.
3. Match each result back to the original events using its normalized `ip`. Preserve the event timestamps and counts.
4. Write enriched records to a separate measurement such as `suricata_geo` and chart them in Home Assistant.

This workflow is an integration example. The repository supplies the lookup API. Your n8n workflow controls which events to enrich and where to store them.

**Map tip:** Keep anomaly counts separate from blocked alerts. One noisy IP can dominate a map. A location estimate may point to a VPN exit or hosting provider and cannot establish who initiated the traffic.

## Docker

Run Docker commands from the directory containing `Dockerfile` and `Sanctum.csproj`. Use Linux containers. The multi-stage build restores NuGet packages, publishes the Release build and runs the self-tests. The build does not need your MaxMind credentials or databases.

### Build and run on one host

If you’re building on the same Docker host that will run the API, you can skip the registry.

```bash
docker build -t sanctum-geoip:1.2.0 .
```

In `compose.yaml`, set `services.api.image` to `sanctum-geoip:1.2.0` and skip to [Deploy with TSDProxy](#deploy-with-tsdproxy). The image must be on the same Docker host.

### Publish to a private registry

Use this path when you build on a workstation and deploy to another host. Replace **`registry.example.com`** with your registry hostname, including the port if required. Use `https://` for web requests only. The commands below work in Bash and PowerShell. On Windows, use `curl.exe` if PowerShell aliases `curl`.

**1. Check connectivity.** Both the build machine and deployment host need access to the registry. Connect to your private network first if required.

```bash
docker version
curl -i https://registry.example.com/v2/
```

HTTP 200 means the registry answered. HTTP 401 means it requires authentication. Neither confirms write access. If required, sign in with an account that can push to the repository.

```bash
docker login registry.example.com
```

**2. Build and tag the image.** This example targets an x86-64 Linux server. Use `linux/arm64` for an ARM64 server. Change the release number consistently for future builds.

```bash
docker build --platform linux/amd64 -t registry.example.com/sanctum-geoip:1.2.0 .
```

**3. Push and verify the release.** Inspect the remote manifest after the push succeeds.

```bash
docker push registry.example.com/sanctum-geoip:1.2.0
docker buildx imagetools inspect registry.example.com/sanctum-geoip:1.2.0
```

Optionally, update `latest` when you want it to point to this release. Keep the versioned tag in Compose so you can roll back to a known release.

```bash
docker tag registry.example.com/sanctum-geoip:1.2.0 registry.example.com/sanctum-geoip:latest
docker push registry.example.com/sanctum-geoip:latest
```

**4. Pull from the deployment host.** If authentication is required, sign in there with a pull-only account or configure registry credentials for your deployment tool.

```bash
docker pull registry.example.com/sanctum-geoip:1.2.0
```

**5. Set the image in Compose.** Replace the entire `image:` line under `services.api` with the exact image you pushed. Substitute your real registry for `registry.example.com`. Leave the updater image and all other service settings intact.

```yaml
services:
  api:
    image: registry.example.com/sanctum-geoip:1.2.0
```

### Deploy with TSDProxy

This stack assumes **TSDProxy v2 or v3** already watches the target Docker host. TSDProxy discovers the API from Docker labels and forwards tailnet HTTPS on port 443 to HTTP on container port 8787. No Docker host port is published.

1. Confirm that the external network in `compose.yaml` matches the Docker bridge network used by TSDProxy. Use a dedicated proxy network shared only with trusted containers. If needed, create one and attach TSDProxy to it in its own stack first.
2. Place [compose.yaml](compose.yaml) on the same Docker host as TSDProxy. Use a recent Docker Compose v2 release that supports environment-backed secrets.
3. Copy `.env.example` to `.env` beside `compose.yaml` if needed. Fill in the three credentials below. Leave `VALKEY_PASSWORD=` present when Valkey is disabled. The image, proxy labels and Docker network belong in `compose.yaml`.

```dotenv
MAXMIND_ACCOUNT_ID=
MAXMIND_LICENSE_KEY=
GEOIP_API_TOKEN=
VALKEY_ENABLED=false
VALKEY_PASSWORD=
```

4. From the directory containing `compose.yaml`, validate the configuration and start the services.

```bash
docker compose config -q
docker compose up -d
docker compose ps
docker compose logs --tail 50 updater
```

The updater downloads both databases into a shared volume and checks daily for updates.

5. Find the assigned HTTPS hostname in TSDProxy or the Tailscale admin console. From an authorized tailnet client, open `https://geoip.<your-tailnet>.ts.net/health` using the actual hostname. Expect `{"ready":true}` after both downloads complete.
6. Use that HTTPS origin in n8n. Send the Bearer token for lookup and statistics routes. Limit tailnet access to intended clients and leave Funnel disabled.

**Network boundary:** The API joins the existing proxy network. Other containers on that network can contact it directly, so keep Bearer authentication enabled. The updater uses a separate network with outbound internet access and has proxy discovery disabled. Neither service needs the Docker socket.

| Symptom | Check |
| --- | --- |
| External network missing | Verify that the external network in `compose.yaml` exists on the Docker host and that TSDProxy is attached to it. |
| Image pull denied | Check `services.api.image` in `compose.yaml` and the registry credentials on the Docker host. |
| No tailnet hostname | Confirm the Docker provider watches this host, the proxy is authenticated and the name is available. |
| HTTP 502 | Check that TSDProxy shares the API network and can reach port 8787 over HTTP. |
| HTTP 503 from /health | Check the updater logs, MaxMind credentials and shared database volume. |

For TSDProxy v1, replace `tsdproxy.port.1` with `tsdproxy.container_port: "8787"`. Use only the label format for your installed version.

[TSDProxy Docker labels](https://almeidapaulopt.github.io/tsdproxy/docs/v3/providers/docker/)

## Configuration

| Variable | Default | Purpose |
| --- | --- | --- |
| `GEOIP_DB_DIR` | `./databases` locally, `/db` in Docker | MMDB directory |
| `GEOIP_AUTO_DOWNLOAD` | `true` | Enable local development downloads |
| `BATCH_MAX_SIZE` | `500` | Input limit before deduplication |
| `MEMORY_CACHE_MAX_SIZE` | `10000` | Capacity for roughly 10,000 fully cached IPs |
| `MEMORY_CACHE_TTL` | `3600` | Memory lifetime in seconds |
| `GEOIP_CACHE_TTL` | `604800` | Shared City cache lifetime in seconds |
| `ASN_CACHE_TTL` | `86400` | Shared ASN cache lifetime in seconds |
| `NEGATIVE_CACHE_TTL` | `3600` | Lifetime for missing records in seconds |
| `VALKEY_ENABLED` | `false` | Connect to an existing Valkey or Redis server |

Start with memory caching. To share results across instances, configure the `VALKEY_*` settings in `.env` using [`.env.example`](.env.example) as a reference. Use a dedicated key prefix and restrict cache access because keys contain IP addresses.

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| `503` from `/health` | Check for `GeoLite2-City.mmdb` and `GeoLite2-ASN.mmdb`. Both builds must be less than 14 days old. Allow up to 15 seconds for reload. |
| Downloads fail | Check the MaxMind account ID, license key, network access and write permissions. Restart local debugging after editing `.env`. |
| `401` from a protected route | Use your API token. Scalar adds the Bearer prefix for you. |
| `400` from a batch | One invalid or private address rejects the entire batch. Check the input count before deduplication. |
| Scalar is missing | Use the Debug build and Development profile. The production image omits interactive docs. |
| Windows says `Sanctum.dll` is locked | Stop the previous debug session with **Shift+F5** before rebuilding. |

## Attribution

This product includes GeoLite2 data created by MaxMind, available from [www.maxmind.com](https://www.maxmind.com/). Databases are downloaded at runtime. See [MaxMind’s GeoLite documentation](https://dev.maxmind.com/geoip/geolite2-free-geolocation-data/) for usage and attribution requirements.

Built by **AJ Tatum** for **Neon Sanctum**. Follow the homelab experiments, smart home projects and occasional side quests at [ADHD Homelab](https://adhdhomelab.com/).
