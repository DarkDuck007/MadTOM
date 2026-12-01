# Command-Line & Scripts Reference

This guide provides an exhaustive reference for all executables, build scripts, deployment tools, and publishing utilities in the MADTOM project.

---

## Table of Contents

- [Command-Line \& Scripts Reference](#command-line--scripts-reference)
  - [Table of Contents](#table-of-contents)
  - [Scripts Reference](#scripts-reference)
    - [1. `./build.sh` — Unified Project Build](#1-buildsh--unified-project-build)
      - [Syntax](#syntax)
      - [Options](#options)
      - [Examples](#examples)
    - [2. `./publish.sh` — .NET Self-Contained Linux Publishing](#2-publishsh--net-self-contained-linux-publishing)
      - [Syntax](#syntax-1)
      - [Options](#options-1)
      - [Examples](#examples-1)
    - [3. `./deploy.sh` — Remote SSH/Sudo Daemon Deployment](#3-deploysh--remote-sshsudo-daemon-deployment)
      - [Key Features:](#key-features)
      - [Syntax](#syntax-2)
      - [Options](#options-2)
      - [Examples](#examples-2)
    - [4. `MADTOM_GOLANG/build.sh` — Go Multi-Architecture Compiler](#4-madtom_golangbuildsh--go-multi-architecture-compiler)
      - [Syntax](#syntax-3)
      - [Options](#options-3)
      - [Examples](#examples-3)
  - [Executables Reference](#executables-reference)
    - [1. `madtom-daemon` — Node Telemetry Agent](#1-madtom-daemon--node-telemetry-agent)
      - [Command Arguments](#command-arguments)
      - [Execution Examples](#execution-examples)
    - [2. `madtom-collector` — Central Telemetry Hub](#2-madtom-collector--central-telemetry-hub)
      - [Command Arguments](#command-arguments-1)
      - [Execution Examples](#execution-examples-1)
    - [3. `squeeze-server` — SQUEEZE Media Transcoding Daemon](#3-squeeze-server--squeeze-media-transcoding-daemon)
      - [Command Arguments](#command-arguments-2)
      - [Execution Examples](#execution-examples-2)
    - [4. `MADTOM.Studio` — Modular Operations Host Shell](#4-madtomstudio--modular-operations-host-shell)
      - [Running](#running)
    - [5. `MADTOM.Plugins.Telemetry.App` — Standalone Telemetry Client](#5-madtompluginstelemetryapp--standalone-telemetry-client)
      - [Running](#running-1)
    - [6. `MADTOM.Plugins.Squeeze.App` — Standalone SQUEEZE Client](#6-madtompluginssqueezeapp--standalone-squeeze-client)
      - [Running](#running-2)
    - [7. `madtom-feedd` — Headless Video Feed Engine Daemon](#7-madtom-feedd--headless-video-feed-engine-daemon)
      - [Command Arguments](#command-arguments-3)
      - [Execution Examples](#execution-examples-3)
    - [8. `MADTOM.Plugins.VideoFeedCenter.App` — Standalone Video Feed Center Client](#8-madtompluginsvideofeedcenterapp--standalone-video-feed-center-client)
      - [Running](#running-3)
    - [9. `MADTOM.Plugins.IPCam.App` — Standalone IPCam Client](#9-madtompluginsipcamapp--standalone-ipcam-client)
      - [Running](#running-4)
    - [10. `noxchat-probe` — NoxChat Bridge & Control Daemon](#10-noxchat-probe--noxchat-bridge--control-daemon)
      - [Command Arguments](#command-arguments-4)
      - [Loopback Security Model](#loopback-security-model)
      - [Execution Examples](#execution-examples-4)
    - [11. `MADTOM.Plugins.NoxAI.App` — Standalone NOX AI Control Center](#11-madtompluginsnoxaiapp--standalone-nox-ai-control-center)
      - [Running](#running-5)
    - [12. `slideforge-probe` — SlideForge Control Daemon](#12-slideforge-probe--slideforge-control-daemon)
      - [Command Arguments](#command-arguments-5)
      - [Security & Transport Model](#security--transport-model)
      - [Execution Examples](#execution-examples-5)
    - [13. `MADTOM.Plugins.SlideForge.App` — Standalone SlideForge Control Center](#13-madtompluginsslideforgeapp--standalone-slideforge-control-center)
      - [Running](#running-6)

---

## Scripts Reference

### 1. `./build.sh` — Unified Project Build

Located at the repository root. Compiles the Go backend daemons (`madtom-collector`, `madtom-daemon`, `squeeze-server`) and builds the C# .NET solution (`MADTOM.sln`).

#### Syntax
```bash
./build.sh [OPTIONS]
```

#### Options
| Option | Argument | Description |
|---|---|---|
| `-a`, `--arch` | `amd64` \| `arm64` \| `arm` \| `all` | Target architecture for Go backend (default: host architecture) |
| `--release` | *(none)* | Build Go and .NET with release optimizations (strips Go debug symbols) |
| `--debug` | *(none)* | Build projects in Debug configuration (default) |
| `--test` | *(none)* | Run full Go test suite (`go test ./...`) and all decoupled .NET test projects |
| `--test-plugin` | `NAME` | Run targeted tests for a plugin (`telemetry`, `squeeze`, `videofeedcenter`, `ipcam`, `android`, `mediacenter`, `noxai`, `slideforge`, `audiosync`, `vna`, `connection`, `studio`) |
| `--clean` | *(none)* | Remove previous build artifacts prior to compiling |
| `-h`, `--help` | *(none)* | Display help message and exit |

#### Examples
```bash
# Standard debug build of all projects
./build.sh

# Build release binaries and run full automated test suites
./build.sh --release --test

# Run targeted build and tests for SQUEEZE only
./build.sh --test-plugin squeeze

# Run targeted build and tests for Telemetry only
./build.sh --test-plugin telemetry

# Run targeted build and tests for MADTOM Studio host only
./build.sh --test-plugin studio

# Build Go daemons specifically for ARM64 and build .NET solution
./build.sh --arch arm64

# Clean previous outputs and build for all Go architectures
./build.sh --clean --arch all --release
```

---

### 2. `./publish.sh` — .NET Self-Contained Linux Publishing

The root `./publish.sh` calls the publisher under `MADTOM_DOTNET`. It uses the .NET 11 SDK and defaults to managed, self-contained Linux executables. Both publish modes include the runtime needed by the application.

- Managed output goes to `MADTOM_DOTNET/publish/<rid>/`.
- Native AOT output goes to `MADTOM_DOTNET/publish/aot/<rid>/<executable>/`. Deploy the full application directory so its native libraries and resources stay with the executable.

Native AOT publishing requires the Linux native compiler, linker, C library headers, and zlib development package for the target. For cross-architecture builds, provide a matching compiler and sysroot. Build against the oldest glibc baseline you deploy to and verify the target CPU requirements for .NET 11. See [Microsoft's Native AOT prerequisites](https://learn.microsoft.com/dotnet/core/deploying/native-aot/) and [hardware requirements](https://learn.microsoft.com/dotnet/core/compatibility/jit/11/minimum-hardware-requirements).

#### Syntax
```bash
./publish.sh [OPTIONS]
```

#### Options
| Option | Argument | Description |
|---|---|---|
| `-a`, `--arch`, `-r`, `--rid` | `linux-x64` \| `linux-arm64` \| `linux-arm` \| `all` | Target Linux RID/architecture (default: host RID). Aliases: `x64`, `amd64`, `arm64`, `aarch64`, `arm`, `armv7` |
| `-p`, `--project` | `studio` \| `telemetry-app` \| `squeeze-app` \| `videofeedcenter-app` \| `ipcam-app` \| `feedd` \| `android-app` \| `mediacenter-app` \| `noxai-app` \| `slideforge-app` \| `audiosync-app` \| `vna-app` \| `connection-app` \| `all` | Project to publish (default: `all`). `console` accepted as legacy alias for `studio`. |
| `-c`, `--config` | `Release` \| `Debug` | Build configuration (default: `Release`) |
| `--aot` | *(none)* | Publish Native AOT for the selected project and Linux RID |
| `--single-file` | *(none)* | Package into single-file executable (default: enabled) |
| `--no-single-file` | *(none)* | Output loose directory of assemblies and native shared libraries |
| `--clean` | *(none)* | Delete previous artifacts for the selected publish mode |
| `-h`, `--help` | *(none)* | Display help message and exit |

#### Examples
```bash
# Publish all projects for host architecture
./publish.sh

# Cross-publish for 64-bit ARM Linux (e.g. Raspberry Pi 4/5, Oracle ARM, AWS Graviton)
./publish.sh --arch arm64

# Cross-publish for all supported Linux architectures (x64, arm64, armv7)
./publish.sh --arch all

# Publish only the main desktop studio application for ARM64
./publish.sh -p studio -a linux-arm64

# Publish only the standalone NOX AI Control Center application
./publish.sh -p noxai-app

# Publish the Native AOT build of Studio
./publish.sh --aot -p studio -a linux-x64
```

`--no-single-file` is available for managed publishing.

#### Studio and IPCam Android APKs

Use the .NET 11 Android workload, Microsoft OpenJDK 21, and the Android SDK. Install the Android NDK for Native AOT validation. Run from `MADTOM_DOTNET` so the SDK pin applies.

```bash
cd MADTOM_DOTNET
dotnet workload update --version 11.0.100.1
dotnet workload install android --version 11.0.100.1
dotnet publish src/Host/MADTOM.Studio.Android/MADTOM.Studio.Android.csproj -c Release -r android-arm64
dotnet publish src/Plugins/IPCam/MADTOM.Plugins.IPCam.Android/MADTOM.Plugins.IPCam.Android.csproj -c Release -r android-arm64
```

The embedded Video Feed Center ingest server runs in desktop Studio and `madtom-feedd`. Android Studio displays the module and its server availability. IPCam Android can pair with the desktop or daemon server.

Release APKs use CoreCLR with the workload's ReadyToRun default. Add `-p:PublishAot=true` to either publish command to validate the experimental Native AOT build. The **Android publish validation** workflow publishes both runtime modes for the supported Android RIDs. On a physical device, check Studio startup and IPCam camera permission, preview, pairing, and streaming.

---

### 3. `./deploy.sh` — Remote SSH/Sudo Daemon Deployment

Located at `MADTOM_GOLANG/deploy.sh` and symlinked to root `./deploy.sh`. Deploys Go daemons to a remote Linux host via SSH, staging in `/tmp`, copying into the destination with `sudo`, and restarting the remote systemd service.

#### Key Features:
- **Multi-Host YAML Deployment**: Deploy to multiple servers sequentially with a single command via `-c / --config deploy.yaml`.
- **SSH Config & Host Aliases**: Seamlessly resolves short names / aliases defined in `~/.ssh/config` (via `ssh -G <host>`), automatically loading configured users, hostnames, and ports.
- **SSH Key & Passwordless Sudo Auto-Detection**: Probes for public key authentication and passwordless sudo (`sudo -n`) on the remote host, skipping password prompts entirely when key-based auth and sudo privileges are configured.
- **Project Selection & Aliases**: Supports building and deploying any backend project via `-P / --project / --app` (e.g. `madtom-daemon`, `madtom-collector`, `squeeze-server`, `noxchat-probe`, `slideforge-probe`, `madtom-tsdb-merge`), automatically resolving matching binary paths, systemd service units, and destination paths.
- **Automatic Service Installation**: Detects when a remote systemd service is nonexistent and automatically uploads and installs the matching unit file from `MADTOM_GOLANG/systemd/`, creates companion working directories, stages initial configuration (e.g. `/etc/squeeze/squeeze.yaml`), and enables the service.
- **Custom Service Overrides & Manual Installation**: Override systemd service unit name per server or globally via `-s / --service`, or force unit file installation/updates using `-i / --install-service` or `--service-file PATH`.
- **Architecture Auto-Detection & Build Caching**: When `--arch auto` (default) is used, queries `uname -m` over SSH and compiles for the remote architecture automatically, caching builds across identical target architectures.
- **Binary Architecture Validation**: Uses `file -b` to verify the binary matches the destination architecture before uploading, preventing remote `Exec format error`.
- **Safe Sudo Staging**: Passes the sudo password securely via standard input without exposing it in process listings.
- **Systemd Alignment**: Inspects the remote service's `ExecStart` path and automatically syncs the binary to that location.

#### Syntax
```bash
./deploy.sh [OPTIONS] [USER@HOST | HOST | USER HOST]
./deploy.sh -c config.yaml [OPTIONS]
```

#### Options
| Option | Argument | Default | Description |
|---|---|---|---|
| `-c`, `--config` | `PATH` | *(none)* | Path to YAML configuration file for multi-host deployment |
| `-P`, `--project`, `--app` | `NAME` | `madtom-daemon` | Project to build and deploy (`daemon`, `collector`, `squeeze`, `probe` / `noxchat-probe` / `noxchat`, `slideforge-probe` / `slideforge` / `sf-probe`, `merge`, or custom `cmd/<name>`) |
| `--list-projects` | *(none)* | *(none)* | Display available MADTOM Go projects and their default mappings |
| `-i`, `--install-service` | *(none)* | Auto | Force installation/overwrite of remote systemd service unit file (auto-installs if missing) |
| `--service-file` | `PATH` | Project default | Explicit local path to systemd service unit file to install |
| `-u`, `--user` | `USER` | Auto / Prompted | Remote SSH username (auto-resolved from `~/.ssh/config` or local user if omitted) |
| `-h`, `--host` | `HOST` | Prompted | Remote hostname, IP address, or SSH config alias (e.g. `tp1`) |
| `-p`, `--port` | `PORT` | `22` | SSH port (or port configured in `~/.ssh/config`) |
| `-b`, `--binary` | `PATH` | Project default | Local executable to deploy (e.g. `bin/madtom-daemon`, `bin/madtom-collector`, `bin/noxchat-probe`) |
| `-d`, `--dest` | `PATH` | Project default | Remote target destination path |
| `-s`, `--service` | `NAME` | Project default | Remote systemd service name to restart |
| `-a`, `--arch` | `amd64` \| `arm64` \| `arm` \| `auto` | `auto` | Target architecture (auto-probed via SSH) |
| `--ssh-pass` | `PASS` | *(none)* | Remote SSH login password (omitted if SSH keys are available) |
| `--sudo-pass` | `PASS` | *(none)* | Remote sudo elevation password (omitted if passwordless sudo is available) |
| `--build` | *(none)* | Disabled | Force local Go compilation before deployment |
| `--dry-run` | *(none)* | Disabled | Validate deployment configuration without connecting or altering remote host |
| `--help` | *(none)* | *(none)* | Show usage help and exit |

#### Examples
```bash
# Deploy noxchat-probe to tp1 and restart noxchat-probe.service
./deploy.sh -P probe tp1

# Deploy daemon to an SSH config alias using public key and passwordless sudo
./deploy.sh tp1

# Deploy squeeze to tp1 (automatically installs unit file and initial config if service does not exist)
./deploy.sh -P squeeze tp1

# Deploy madtom-collector to a remote host using project selection
./deploy.sh -P collector tp1

# List all available Go projects and their default target mappings
./deploy.sh --list-projects

# Multi-host deployment from YAML config
./deploy.sh -c deploy.yaml

# Deploy to multiple hosts overriding the restarted systemd service name
./deploy.sh -c deploy.yaml -s madtomd.service

# Non-interactive single-host deployment with CLI passwords
./deploy.sh -u danial -h la.realiteam.art --ssh-pass secret123 --sudo-pass secret123

# Interactive deployment (prompts for user, host, and password if needed)
./deploy.sh

# Deploy to an ARM64 server, forcing compilation
./deploy.sh -u danial -h 10.0.0.12 -a arm64 --build
```

---

### 4. `MADTOM_GOLANG/build.sh` — Go Multi-Architecture Compiler

Dedicated compilation script for Go backend binaries (`madtom-daemon`, `madtom-collector`, `squeeze-server`).

**Output directory**: `MADTOM_GOLANG/bin/` and `MADTOM_GOLANG/bin/linux_{arch}/`

#### Syntax
```bash
./MADTOM_GOLANG/build.sh [OPTIONS]
```

#### Options
| Option | Argument | Default | Description |
|---|---|---|---|
| `-a`, `--arch` | `amd64` \| `arm64` \| `arm` \| `all` | Host arch | Architecture to compile for |
| `-p`, `--package` | `daemon` \| `collector` \| `squeeze` \| `telemetry` \| `noxchat-probe` \| `slideforge-probe` \| `all` | `all` | Package(s) to compile (`all` includes `madtom-collector`, `madtom-daemon`, `squeeze-server`, `noxchat-probe`, and `slideforge-probe`) |
| `-c`, `--clean` | *(none)* | Disabled | Clean `bin/` directory prior to compiling |
| `--release` | *(none)* | Enabled | Strip debug symbols (`-ldflags="-s -w"`) |
| `--debug` | *(none)* | Disabled | Retain debug symbols |
| `-h`, `--help` | *(none)* | *(none)* | Display help message and exit |

> [!NOTE]
> `noxchat-probe` is not built via `build.sh`. It is compiled directly via:
> ```bash
> cd MADTOM_GOLANG && go build -o bin/noxchat-probe ./cmd/noxchat-probe
> ```
> or deployed via `./deploy.sh -P probe`.

#### Examples
```bash
# Compile all Go services for host architecture
./MADTOM_GOLANG/build.sh

# Compile SQUEEZE transcoding daemon only
./MADTOM_GOLANG/build.sh -p squeeze

# Compile all daemons for ARM64
./MADTOM_GOLANG/build.sh --arch arm64

# Compile only madtom-daemon for 32-bit ARM (ARMv7)
./MADTOM_GOLANG/build.sh -p daemon -a arm

# Compile all Go services across all architectures (amd64, arm64, arm)
./MADTOM_GOLANG/build.sh --arch all
```

---

## Executables Reference

### 1. `madtom-daemon` — Node Telemetry Agent

The daemon runs on each monitored Linux host. It samples CPU, memory, network interfaces, block I/O, processes, and optional TWAMP latency probes.

#### Command Arguments
| Argument | Type | Default | Description |
|---|---|---|---|
| `-node-id` | `string` | System hostname | Unique identifier for this monitored node reported in the UI and TSDB |
| `-mode` | `string` | `push` | Ingestion mode: `push`, `pull`, or `reverse-push` |
| `-collector` | `host:port` | `127.0.0.1:50051` | Collector gRPC address (used in `push` mode) |
| `-listen-port` | `int` | `50052` | Port daemon listens on (used in `pull` and `reverse-push` modes) |
| `-spool-dir` | `path` | `/tmp/madtom/wal` | Local WAL directory containing grouped segment files and durable `wal-state.json` replay cursors |
| `-max-spool-mb` | `int64` | `1024` (1 GB) | Maximum disk space for WAL spool before circular segment eviction |
| `--migrate` | `bool` | `false` | Run pending, versioned WAL migrations on startup, before collection or transport, then continue normal operation. Failure exits startup. |
| `-zstd` | `bool` | `false` | Enable zstd compression for on-disk WAL segments and gRPC batches |
| `-twamp-target` | `string` | `""` | Target TWAMP Light UDP reflector (`collector`, `auto`, bare IP/host, or `host:port`) |
| `-twamp-port` | `int` | `862` | Default UDP port for TWAMP Light probing when target lacks an explicit port |
| `-twamp-clocks-synchronized` | `bool` | `false` | Assert synchronized clocks (NTP/PTP) to enable true one-way latency |

To migrate an existing spool, stop its daemon and restart with the same settings plus `--migrate`:

```bash
./madtom-daemon --migrate -spool-dir=/var/lib/madtomd/wal -node-id=my-node
```

Include your usual mode, collector, quota and compression flags. Successful migration continues into normal daemon operation; repeated use skips completed versions. Without `--migrate`, startup never runs the migration suite. An interrupted migration blocks normal startup and instructs you to restart with `--migrate`. The daemon holds an exclusive spool-directory lock; older binaries do not honor this lock, so stop them first.

Version 0 means an unversioned legacy spool. Version 1 repacks pending records into replay-sized batches, preserving sample order and acknowledged prefixes. Migration temporarily needs space for both the original spool and its replacements; staging does not evict data to meet `-max-spool-mb`. Replacement encoding follows `-zstd`, so converting compressed originals to raw may require substantially more space. Normal quota eviction resumes after startup.

A single sample exceeding the replay limit, corrupt/incomplete records, or data beyond the 64 MiB record/decode safety bounds stops migration with an error. Originals remain intact before cutover; oversized individual samples still need a future transport-format solution. This command does not migrate Collector databases or UI caches. Newer unsupported WAL versions are rejected; downgrade compatibility is not promised.


#### Execution Examples
```bash
# Push Mode (Daemon connects to central collector)
./madtom-daemon \
  -node-id="web-node-01" \
  -mode="push" \
  -collector="collector.internal:50051" \
  -spool-dir="/var/lib/madtomd/wal" \
  -max-spool-mb=2048

# Pull Mode (Daemon listens on port 50052; collector polls it)
./madtom-daemon \
  -node-id="db-node-01" \
  -mode="pull" \
  -listen-port=50052 \
  -spool-dir="/var/lib/madtomd/wal"

# Reverse-Push Mode (Daemon listens; collector connects, daemon streams back)
./madtom-daemon \
  -node-id="edge-node-01" \
  -mode="reverse-push" \
  -listen-port=50052

# Enabling TWAMP Light Latency Probes against the Collector
./madtom-daemon \
  -node-id="edge-node-01" \
  -mode="push" \
  -collector="collector.internal:50051" \
  -twamp-target="collector" \
  -twamp-clocks-synchronized=true

# Enabling TWAMP Probes against a custom gateway port
./madtom-daemon \
  -node-id="edge-node-02" \
  -mode="push" \
  -collector="collector.internal:50051" \
  -twamp-target="gateway.internal:8620"
```

---

### 2. `madtom-collector` — Central Telemetry Hub

The collector aggregates telemetry from all daemons, persists metrics into an embedded CockroachDB Pebble TSDB, manages live subscriptions, provides a native TWAMP Light UDP reflector, and serves operator UI queries via gRPC.

#### Command Arguments
| Argument | Type | Default | Description |
|---|---|---|---|
| `-name` | `string` | `"Local Collector"` | Display name shown on UI node cards |
| `-port` | `int` | `50051` | Unified gRPC TCP port (serves ingestion, live streaming, and UI queries) |
| `-twamp-port` | `int` | `862` | UDP port for native RFC 5357 TWAMP Light reflector (`0` disables). Note: port 862 requires `CAP_NET_BIND_SERVICE` or root. |
| `-data-dir` | `path` | `/tmp/madtom/collector_data` | Pebble TSDB directory path for persistent time-series data |
| `-pull-targets` | `string` | `""` | Comma-separated list of pull daemons: `node-id@host:port,...` |
| `-pull-interval` | `duration` | `1s` | Polling frequency for pull targets (default 1s for 1Hz resolution) |
| `-reverse-push-targets` | `string` | `""` | Comma-separated list of reverse-push targets: `node-id@host:port,...` |

#### Execution Examples
```bash
# Basic standalone collector with native TWAMP reflector
./madtom-collector \
  -name="Lab Gateway" \
  -port=50051 \
  -twamp-port=862 \
  -data-dir="/var/lib/madtom-collector/data"

# Standalone collector with unprivileged TWAMP port
./madtom-collector \
  -name="Lab Gateway" \
  -port=50051 \
  -twamp-port=8620 \
  -data-dir="/var/lib/madtom-collector/data"

# Basic standalone collector with standard port 862
./madtom-collector \
  -name="Primary Hub" \
  -port=50051 \
  -twamp-port=862 \
  -data-dir="/var/lib/madtom/collector_data"

# Collector polling pull-mode nodes across subnets
./madtom-collector \
  -name="Hub-East" \
  -port=50051 \
  -data-dir="/var/lib/madtom/collector_data" \
  -pull-targets="Node1@10.0.1.10:50052,Node2@10.0.1.11:50052" \
  -pull-interval=1s

# Collector connecting to reverse-push daemons behind NATs/firewalls
./madtom-collector \
  -name="Cloud Hub" \
  -port=50051 \
  -data-dir="/var/lib/madtom/collector_data" \
  -reverse-push-targets="Sakura1@realiteam.art:50052,La1@la.realiteam.art:50052"
```

---

### 3. `squeeze-server` — SQUEEZE Media Transcoding Daemon

The SQUEEZE backend daemon orchestrates local or remote FFmpeg encoding pipelines, hardware acceleration probes (NVENC, VAAPI, QSV), priority job queue management, and chunked media streaming.

- **Technology**: Go
- **Executable**: `MADTOM_GOLANG/bin/squeeze-server` (aliased as `madtom-squeeze`)
- **Configuration**: `MADTOM_GOLANG/configs/squeeze/squeeze.yaml`
- **Systemd Unit**: `MADTOM_GOLANG/systemd/squeeze-server.service`

#### Command Arguments
| Argument | Type | Default | Description |
|---|---|---|---|
| `-config`, `-c` | `string` | `""` | Path to YAML configuration file |
| `-host` | `string` | `0.0.0.0` | HTTP bind network address |
| `-port` | `int` | `8080` | HTTP listening port (1-65535) |
| `-workers` | `int` | `1` | Maximum concurrent FFmpeg encoding jobs |
| `-queue-size` | `int` | `128` | Maximum number of waiting jobs in the queue |
| `-scratch` | `path` | `/tmp/squeeze/scratch` | Dedicated temporary directory for active uploads and chunked processing |
| `-output` | `path` | `/tmp/squeeze/output` | Dedicated storage directory for finished transcode outputs |
| `-retention` | `duration` | `24h` | Retention duration for finished outputs before cleanup |
| `-node-id` | `string` | Hostname | Human-readable node identifier advertised across LAN and mDNS |
| `-ffmpeg` | `string` | `ffmpeg` | Path or binary name for the FFmpeg executable |
| `-ffprobe` | `string` | `ffprobe` | Path or binary name for the FFprobe executable |
| `-mdns` | `bool` | `true` | Enable zero-configuration LAN discovery advertisement via mDNS |
| `-token` | `string` | `""` | Optional bearer token for API authentication (`Authorization: Bearer <token>`) |

#### Execution Examples
```bash
# Basic standalone transcoding server
./squeeze-server -port=8080 -workers=2 -node-id="TRANSCODE-01"

# Running with YAML configuration file
./squeeze-server -config=/etc/squeeze/squeeze.yaml

# Systemd service deployment
sudo cp MADTOM_GOLANG/systemd/squeeze-server.service /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl enable --now squeeze-server
```

---

### 4. `MADTOM.Studio` — Modular Operations Host Shell

Both desktop clients also accept `MADTOM_UI_TIMING=1` for compact refresh summaries and five-second UI performance intervals. See [UI baselining commands and metrics](Plugins/Telemetry/ui-and-visualization.md#ui-performance-baselining), including the `tools/Telemetry/summarize_ui_performance.py` log summarizer.
Both desktop clients also accept `MADTOM_UI_TIMING=1` (for full UI performance intervals and refresh summaries) and `MADTOM_DEEPDIVE_TIMING=1` (for end-to-end node transition and chart load measurements). See [deep-dive transition timing](Plugins/Telemetry/ui-and-visualization.md#deep-dive-transition-timing-diagnostics) and [UI baselining commands and metrics](Plugins/Telemetry/ui-and-visualization.md#ui-performance-baselining), including the `tools/summarize_ui_performance.py` log summarizer.

Both desktop clients accept the environment variable `MADTOM_HISTORY_TIMING=1` for opt-in scope-load timing logs on stderr. See [capture commands and timing fields](Plugins/Telemetry/ui-and-visualization.md#history-timing-diagnostics). Omit it to disable.

The primary desktop user interface hosting plugins (Telemetry, SQUEEZE, Android Toolkit, AudioSync, MediaCenter, Nox AI, SlideForge, VNA, Connection Toolkit), fleet topology, downsampled graphs, and process lists.

- **Technology**: Avalonia UI (.NET 11)
- **Executable**: `MADTOM_DOTNET/publish/{OS_arch}/MADTOM.Studio/MADTOM.Studio`

#### Command-Line Options
| Option | Short | Argument | Default | Description |
|---|---|---|---|---|
| `--output` | `-o` | `desktop` \| `drm` | `desktop` | Presentation output mode: standard desktop window or DRM/KMS direct-display appliance mode |
| `--card` | `-c` | `PATH` | `/dev/dri/card0` | Linux DRI card node path (only applicable when `--output drm`) |
| `--scaling` | `-s` | `FACTOR` | `1.0` | Display scaling factor override (e.g. `1.0`, `1.5`, `2.0`, only for `--output drm`) |
| `--help` | `-h` | *(none)* | *(none)* | Show command-line usage information and exit |

#### Running
```bash
# Direct execution (self-contained executable, default desktop window)
./MADTOM_DOTNET/publish/linux-x64/MADTOM.Studio/MADTOM.Studio

# Launch direct-display appliance mode (DRM/KMS without X11/Wayland)
./MADTOM_DOTNET/publish/linux-x64/MADTOM.Studio/MADTOM.Studio --output drm --card /dev/dri/card0 --scaling 1.25

# Or running from source via dotnet CLI
dotnet run --project MADTOM_DOTNET/src/Host/MADTOM.Studio/MADTOM.Studio.csproj

# Run direct-display from source with custom card and scaling
dotnet run --project MADTOM_DOTNET/src/Host/MADTOM.Studio/MADTOM.Studio.csproj -- --output drm --card /dev/dri/card0 --scaling 1.5
```

---

### 5. `MADTOM.Plugins.Telemetry.App` — Standalone Telemetry Client

A standalone, focused telemetry viewer packaging the telemetry plugin directly without the full MADTOM Studio shell.

- **Technology**: Avalonia UI (.NET 11)
- **Executable**: `MADTOM_DOTNET/publish/{OS_arch}/MADTOM.Plugins.Telemetry.App/MADTOM.Plugins.Telemetry.App`

#### Running
```bash
dotnet run --project MADTOM_DOTNET/src/Plugins/Telemetry/MADTOM.Plugins.Telemetry.App/MADTOM.Plugins.Telemetry.App.csproj
```

---

### 6. `MADTOM.Plugins.Squeeze.App` — Standalone SQUEEZE Client

A standalone, focused media transcoding client packaging the SQUEEZE plugin directly, allowing dedicated queue monitoring, media job submission, hardware probing, and transcode control.

- **Technology**: Avalonia UI (.NET 11)
- **Executable**: `MADTOM_DOTNET/publish/{OS_arch}/MADTOM.Plugins.Squeeze.App/MADTOM.Plugins.Squeeze.App`

#### Running
```bash
dotnet run --project MADTOM_DOTNET/src/Plugins/Squeeze/MADTOM.Plugins.Squeeze.App/MADTOM.Plugins.Squeeze.App.csproj
```

---

### 7. `madtom-feedd` — Headless Video Feed Engine Daemon

The dedicated background engine daemon powering multi-channel video feed ingestion, SRT/RTP packet routing, GPU frame hardware decoding (via VAAPI / NVDEC), and local IPC distribution.

- **Technology**: .NET 11 Daemon / Avalonia-decoupled headless service
- **Executable**: `MADTOM_DOTNET/publish/{OS_arch}/madtom-feedd/madtom-feedd`
- **Default IPC Socket**: `/tmp/madtom-feedd.sock`
- **Default Network Port**: `7443` (TCP/mTLS)

#### Command Arguments
| Argument | Type | Default | Description |
|---|---|---|---|
| `[port]` | `int` | `7443` | Optional TCP port to bind the remote mTLS video management endpoint |

#### Execution Examples
```bash
# Start the daemon with default port 7443 and UNIX domain socket IPC
./MADTOM_DOTNET/publish/linux-x64/madtom-feedd/madtom-feedd

# Run daemon with custom network port 8443
./MADTOM_DOTNET/publish/linux-x64/madtom-feedd/madtom-feedd 8443

# Run from source via dotnet CLI
dotnet run --project MADTOM_DOTNET/src/Plugins/VideoFeedCenter/MADTOM.Feed.Daemon/MADTOM.Feed.Daemon.csproj
```

---

### 8. `MADTOM.Plugins.VideoFeedCenter.App` — Standalone Video Feed Center Client

A standalone, focused multi-camera and stream grid monitoring client packaging the Video Feed Center plugin directly without the full MADTOM Studio shell.

- **Technology**: Avalonia UI (.NET 11)
- **Executable**: `MADTOM_DOTNET/publish/{OS_arch}/MADTOM.Plugins.VideoFeedCenter.App/MADTOM.Plugins.VideoFeedCenter.App`

#### Running
```bash
dotnet run --project MADTOM_DOTNET/src/Plugins/VideoFeedCenter/MADTOM.Plugins.VideoFeedCenter.App/MADTOM.Plugins.VideoFeedCenter.App.csproj
```

---

### 9. `MADTOM.Plugins.IPCam.App` — Standalone IPCam Client

A standalone, focused camera configuration and streaming utility packaging the IPCam plugin directly, supporting on-device camera discovery, RTSP/SRT streaming parameters, resolution adjustments, and device health inspection.

- **Technology**: Avalonia UI (.NET 11)
- **Executable**: `MADTOM_DOTNET/publish/{OS_arch}/MADTOM.Plugins.IPCam.App/MADTOM.Plugins.IPCam.App`

#### Running
```bash
dotnet run --project MADTOM_DOTNET/src/Plugins/IPCam/MADTOM.Plugins.IPCam.App/MADTOM.Plugins.IPCam.App.csproj
```

---

### 10. `noxchat-probe` — NoxChat Bridge & Control Daemon

The dedicated, lightweight bridge daemon connecting MADTOM Studio to the autonomous Telegram AI agent and memory engine (**NoxChat**). Operates as a systemd service (`noxchat-probe.service`), exposing an authenticated, TLS-encrypted gRPC interface for state streaming, live telemetry, WAL spool retention, server-side log search, chat trace queries, and image library management.

- **Technology**: Go daemon (`MADTOM_GOLANG/cmd/noxchat-probe/main.go`)
- **Executable**: `MADTOM_GOLANG/bin/noxchat-probe` or `/opt/noxchat-probe/bin/noxchat-probe`
- **Default Listen Address**: `:50055` (gRPC over TLS)
- **Default Local Bridge**: `127.0.0.1:50056` (Local loopback framing to Python runtime)
- **mDNS Service**: `_noxchat-probe._tcp.local`

> [!NOTE]
> `noxchat-probe` is not built via `MADTOM_GOLANG/build.sh`. It is compiled directly via:
> ```bash
> cd MADTOM_GOLANG && go build -o bin/noxchat-probe ./cmd/noxchat-probe
> ```
> or deployed to a remote server using `./deploy.sh -P probe`.

#### Command Arguments
| Flag | Type | Default | Description |
|---|---|---|---|
| `-config` | `string` | `""` | Path to NoxChat `config.yaml` to load control center, spool, and search settings |
| `-node-id` | `string` | `""` | Unique Node ID (defaults to system hostname if omitted) |
| `-listen` | `string` | `":50055"` | gRPC listen address and port for incoming MADTOM Studio client connections |
| `-bridge-host` | `string` | `"127.0.0.1"` | Local Python loopback host (must be `127.0.0.1` or `localhost`; non-loopback logs a prominent security warning) |
| `-bridge-port` | `int` | `50056` | Local Python loopback TCP port |
| `-auth-key` | `string` | `""` | SSH-style client authorization key formatted as `noxchat-ed25519-v1:<base64url>` |
| `-auth-key-file` | `string` | `""` | Path to `.env` or key file containing `NOXCHAT_CONTROL_KEY` |
| `-store-raw-logs` | `bool` | `false` | Enable server-side Write-Ahead Logging (WAL) spooling of raw logs and LLM API calls |
| `-max-spool-bytes` | `int64` | `1073741824` | Maximum disk size in bytes for the WAL spool directory (default: 1 GB = $1024^3$ bytes; discards oldest segments upon quota exhaustion) |
| `-gen-key` | `bool` | `false` | Generate a new cryptographically random Ed25519 token, print configuration instructions, and exit immediately |
| `-mdns` | `bool` | `true` | Advertise the daemon on the local subnet via mDNS (`_noxchat-probe._tcp.local`) for zero-configuration discovery |
| `-log-search` | `bool` | `true` | Enable server-side retained-log literal search across WAL spool chunks (`SearchLogs` RPC) |
| `-log-search-concurrency` | `int` | `1` | Maximum number of concurrent retained-log searches allowed |
| `-log-search-max-results` | `int` | `200` | Maximum matching hits returned per search page |
| `-log-search-max-query-bytes` | `int` | `4096` | Maximum literal search query length in bytes |
| `-log-search-chunk-bytes` | `uint64` | `16777216` | Maximum decoded chunk buffer size (16 MB) |
| `-log-search-page-bytes` | `uint64` | `67108864` | Maximum decoded bytes scanned per search page (64 MB) before cooperative yield |
| `-log-search-page-ms` | `int` | `2000` | Cooperative page scan time budget in milliseconds |
| `-log-search-cursor-seconds` | `int` | `300` | Search pagination cursor lifetime in seconds before expiration |

#### Loopback Security Model

The NoxChat probe enforces strict defense-in-depth isolation:
- **Local Loopback Boundary**: The Python NoxChat bot binds its internal telemetry and control server strictly to `127.0.0.1:50056`. It does not accept remote network traffic directly and logs a prominent warning if configured otherwise.
- **Probe Gateway**: `noxchat-probe` acts as the sole network gateway, terminating TLS 1.3, authenticating requests via mutual HMAC-SHA256 signatures with nonce replay protection, and validating client tokens.
- **In-Memory Ring Buffers**: Maintains a 1 MB ring buffer for state/telemetry events and an 8 MB ring buffer for live logs and API calls. On slow network links, ring buffers employ drop-oldest FIFO eviction, completely freeing buffer memory when no clients are connected.

#### Execution Examples
```bash
# Compile binary directly
cd MADTOM_GOLANG && go build -o bin/noxchat-probe ./cmd/noxchat-probe

# Deploy to remote server via deploy.sh
./deploy.sh -P probe tp1

# Generate a new cryptographically secure client authorization key
./MADTOM_GOLANG/bin/noxchat-probe -gen-key

# Run probe daemon loading configuration and credentials from NoxChat files
./MADTOM_GOLANG/bin/noxchat-probe \
    -node-id tp1 \
    -listen :50055 \
    -config /opt/noxchat/config.yaml \
    -auth-key-file /opt/noxchat/.env

# Run probe daemon with enabled WAL spooling and custom 2GB spool budget
./MADTOM_GOLANG/bin/noxchat-probe \
    -node-id tp1 \
    -listen :50055 \
    -store-raw-logs \
    -max-spool-bytes 2147483648

# Run from source via Go toolchain
cd MADTOM_GOLANG && go run ./cmd/noxchat-probe -listen :50055 -node-id dev-probe
```

---

### 11. `MADTOM.Plugins.NoxAI.App` — Standalone NOX AI Control Center

A standalone, focused desktop control center packaging the NOX AI plugin directly without the full MADTOM Studio shell. Provides dedicated access to all 7 workspaces: Telemetry & Usage, Direct Chat, Memories & RAG (including User Profiles & Avatars), Stickers & GIFs, Images, Active Jobs, and Debug (with server-side retained log search, correlated chat trace inspection, Dev Notes from Nox, and BiDi HarfBuzz typography).

- **Technology**: Avalonia UI (.NET 11)
- **Executable**: `MADTOM_DOTNET/publish/{OS_arch}/MADTOM.Plugins.NoxAI.App/MADTOM.Plugins.NoxAI.App`

#### Running
```bash
# Direct execution (self-contained executable)
./MADTOM_DOTNET/publish/linux-x64/MADTOM.Plugins.NoxAI.App/MADTOM.Plugins.NoxAI.App

# Or running from source via dotnet CLI
dotnet run --project MADTOM_DOTNET/src/Plugins/NoxAI/MADTOM.Plugins.NoxAI.App/MADTOM.Plugins.NoxAI.App.csproj
```

---

### 12. `slideforge-probe` — SlideForge Control Daemon

The dedicated Go control daemon bridging MADTOM Studio to the **SlideForge** Python document-generation bot. Exposes a TLS-encrypted, Ed25519-authenticated gRPC service for allowlisted control RPCs, live job/state streaming, WAL log spooling, and mDNS discovery.

- **Technology**: Go daemon (`MADTOM_GOLANG/cmd/slideforge-probe/main.go`)
- **Executable**: `MADTOM_GOLANG/bin/slideforge-probe` or `/opt/slideforge-probe/bin/slideforge-probe`
- **Default Listen Address**: `:50057` (gRPC over TLS)
- **Default Local Bridge**: `127.0.0.1:50058` (bot loopback control channel via `-bot-host` / `-bot-port`)
- **mDNS Service**: `_slideforge-probe._tcp.local`
- **Build & Deploy**:
  - Included in `MADTOM_GOLANG/build.sh` under `-p slideforge-probe` and `-p all` (`./MADTOM_GOLANG/build.sh -p slideforge-probe`).
  - Included in `deploy.sh` under project `slideforge-probe` (aliases `slideforge`, `sf-probe`), deploying `bin/slideforge-probe` to `/opt/slideforge-probe` with `systemd/slideforge-probe.service` (`slideforge-probe.service`).

#### Command Arguments
| Flag | Type | Default | Description |
|---|---|---|---|
| `-node-id` | `string` | System hostname (fallback `"slideforge-node"`) | Unique node ID |
| `-listen` | `string` | `":50057"` | gRPC listen address (over TLS) |
| `-bot-host` | `string` | `"127.0.0.1"` | Bot control-channel loopback host |
| `-bot-port` | `int` | `50058` | Bot control-channel port |
| `-state-dir` | `string` | `"/var/lib/slideforge-probe"` | Directory for persistent TLS identity and WAL spool |
| `-mdns` | `bool` | `true` | Advertise via mDNS (`_slideforge-probe._tcp.local`). The shipped unit passes `-mdns=false` (see note below) |
| `-store-raw-logs` | `bool` | `false` | Store logs and API calls in the WAL spool |
| `-max-spool-bytes` | `int64` | `1073741824` | WAL retention quota in bytes (1 GiB) |
| `-auth-key` | `string` | `""` | Client authorization key (or `SLIDEFORGE_CONTROL_KEY` environment variable) |
| `-auth-key-file` | `string` | `""` | Key file or `.env` file (default lookup `./SlideForge/.env`) |
| `-authorized-keys` | `string` | `""` | Path to an Ed25519 public-key allowlist |
| `-insecure-dev` | `bool` | `false` | Allow startup without authentication keys (logs a warning; disabled by default) |
| `-gen-key` | `bool` | `false` | Generate a new client authorization key (`SLIDEFORGE_CONTROL_KEY=...`) and exit |

> **mDNS on avahi hosts.** The built-in responder (grandcat/zeroconf) also answers for `<hostname>.local` on every interface, docker0 included, and conflicts with `avahi-daemon`: the host is renamed `<hostname>-2.local` and its name can resolve to a bridge address. For that reason `MADTOM_GOLANG/systemd/slideforge-probe.service` runs with `-mdns=false`. Advertise through avahi instead with `sudo install -m 0644 MADTOM_GOLANG/systemd/avahi/slideforge-probe.service /etc/avahi/services/` (set its `node_id` TXT record to the probe's `-node-id`).

#### Security & Transport Model

- **Persistent TLS Identity**: On startup, `slideforge-probe` loads or creates a self-signed TLS certificate under `-state-dir` and logs its SHA-256 fingerprint as `TLS certificate SHA-256: <hex>` for operator TOFU pinning in MADTOM Studio.
- **Ed25519 Authentication**: Clients authenticate via Ed25519 signatures configured with `-auth-key` (or `SLIDEFORGE_CONTROL_KEY`), `-auth-key-file` (default lookup `./SlideForge/.env`), or `-authorized-keys`. The daemon refuses to start without a configured key unless `-insecure-dev` is explicitly passed.
- **Replay Protection**: Verified requests are checked against an in-memory bounded nonce replay cache that rejects duplicate `(timestamp, nonce)` pairs within the validity window.
- **Loopback Bot Bridge**: Connects to the SlideForge bot's local control bridge on `-bot-host` / `-bot-port` (`127.0.0.1:50058` by default).

#### Execution Examples
```bash
# Build via MADTOM_GOLANG/build.sh
./MADTOM_GOLANG/build.sh -p slideforge-probe

# Deploy to a remote host via deploy.sh (aliases: slideforge-probe, slideforge, sf-probe)
./deploy.sh -P slideforge-probe user@node.example.com

# Generate a new Ed25519 client authorization key
./MADTOM_GOLANG/bin/slideforge-probe -gen-key

# Run probe daemon with a public-key allowlist and persistent state directory
./MADTOM_GOLANG/bin/slideforge-probe \
    -node-id sf-node-01 \
    -listen :50057 \
    -bot-host 127.0.0.1 \
    -bot-port 50058 \
    -state-dir /var/lib/slideforge-probe \
    -authorized-keys /etc/slideforge-probe/authorized_keys

# Run from source via Go toolchain (local development only, auth disabled)
cd MADTOM_GOLANG && go run ./cmd/slideforge-probe -state-dir /tmp/sf-probe -insecure-dev
```

---

### 13. `MADTOM.Plugins.SlideForge.App` — Standalone SlideForge Control Center

A standalone, focused desktop control center packaging the SlideForge plugin directly without the full MADTOM Studio shell. Provides dedicated access to all 7 workspaces: Overview & Telemetry, Jobs, Users & Quota, Guides & Tips, Sandbox, Config, and Raw Logs & API.

- **Technology**: Avalonia UI (.NET 11)
- **Executable**: `MADTOM_DOTNET/publish/{OS_arch}/MADTOM.Plugins.SlideForge.App/MADTOM.Plugins.SlideForge.App`
- **Publish Project Key**: `slideforge-app` (`./MADTOM_DOTNET/publish.sh -p slideforge-app`)

#### Running
```bash
# Publish self-contained executable
./MADTOM_DOTNET/publish.sh -p slideforge-app

# Direct execution (self-contained executable)
./MADTOM_DOTNET/publish/linux-x64/MADTOM.Plugins.SlideForge.App/MADTOM.Plugins.SlideForge.App

# Or running from source via dotnet CLI
dotnet run --project MADTOM_DOTNET/src/Plugins/SlideForge/MADTOM.Plugins.SlideForge.App/MADTOM.Plugins.SlideForge.App.csproj
```



