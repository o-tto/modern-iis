<img src="src/Rath/Logo/logo.svg" width="96" alt="The logo of Modern IIS">

# Modern IIS

**Modern Integrated Internet Services** is a web server for Windows and Linux with the management experience of classic IIS. It hosts .NET, Node.js and Python applications, static websites and reverse proxies from a single desktop application, with HTTPS, process isolation and monitoring built in.

[**Download the latest version**](https://github.com/o-tto/modern-iis/releases/latest) · [Installation](#installation) · [Host a website](#host-a-website) · [How it works](#how-it-works) · [Performance](#performance) · [Security](#security)

![Modern IIS Manager](docs/manager.png)

> In this project, **IIS stands for Integrated Internet Services**. It is inspired by Internet Information Services, but is an independent project. It is not made, supported or approved by Microsoft, and contains no code of their IIS. Microsoft, Windows and Internet Information Services are names of Microsoft.

## Features

**Hosting**

- ASP.NET Core, Node.js and Python applications, static websites and single-page applications
- Multiple bindings per website: address, port, host name and wildcard host names
- One application pool per website, with its own process and its own user account
- Several applications under one website, and environment variables per application pool

**Reliability**

- Recycling without lost requests: the new process takes over before the old one stops
- Automatic recovery after a crash, with rapid-fail protection
- Scheduled and memory-based recycling, health checks, and idle applications that sleep
- Configuration history with undo, and encrypted backups that can be restored on another computer

**Reverse proxy**

- Load balancing across multiple servers: round robin, least busy or failover, with health checks and sticky sessions
- Path rules, redirects, HTTP headers, custom error pages and a maintenance page
- WebSockets, and HTTP/2 over HTTPS

**Security**

- Free Let's Encrypt certificates with automatic renewal, and local certificates for private networks
- Sign-in with a password, or with a Google, Microsoft or GitHub account
- IP address restrictions, limits on requests, uploads and bandwidth, and automatic blocking of attackers
- A security check for each website

**Deployment**

- Build and deploy directly from a GitHub repository, manually or automatically
- Test versions that go live with one click, and rollback to an earlier version
- Deployment from a folder or zip file by drag and drop

**Management and monitoring**

- Several servers in one window: install, update and manage other Linux servers over SSH
- Requests, response times, live console output and grouped errors
- Processor and memory use of each website, including the programs that it starts
- Diagnostics that check the ports, application, domain name, certificate and firewall
- Request logs in the IIS format, a status page, and notifications by e-mail or phone
- Scheduled tasks and dynamic DNS

## Installation

Download one file from [Releases](https://github.com/o-tto/modern-iis/releases/latest). Everything Modern IIS itself needs is included.

| System | File |
|---|---|
| Windows (x64) | `ModernIIS.exe` |
| Linux with systemd (x64), such as Ubuntu, Debian, Linux Mint or Fedora | `ModernIIS` |
| Linux with systemd (ARM64), such as a Raspberry Pi | `ModernIIS-arm64` |

1. Open the file. On Linux, first make it executable: `chmod +x ModernIIS`.
2. Under **Components**, choose **Install** next to the server and give permission.
3. Open **Modern IIS Manager** from the menu of your system. The downloaded file can be deleted.

The server runs in the background and starts together with the computer. The Windows file is not signed yet, so Windows warns about an unknown publisher.

**Without a desktop**, run `sudo ./ModernIIS --install`, or install it from another computer with **Connect to a Server...** in the manager.

## Host a website

Every website starts with **Add Website...** in the Actions pane. Enter a name, choose the content, and set the port and host name. When the manager asks to give the website access to its folder, choose **Yes**.

### HTML website

1. Put the files in a folder, with `index.html` at the top level.
2. Choose **Add Website...** and select that folder as **Physical path**.
3. Choose **OK**, and open the website with **Browse** in the Actions pane.

### Vue, React or another compiled front end

1. Build the project:

   ```bash
   npm install
   npm run build
   ```

2. Choose **Add Website...** and select the folder with the result, usually `dist` or `build`.
3. If the front end has its own routes, such as `/products/12`, turn on **Single-page app** in **Basic Settings...**.

To use an API on the same address, add a path rule that sends `/api` to it.

### .NET application

1. Publish the ASP.NET Core project. A front end inside the project is included.

   ```bash
   dotnet publish -c Release -o publish
   ```

2. Choose **Add Website...** and select the `publish` folder, not the folder with the source code.

Applications for .NET 10 run without installing anything else. For an older version, install its ASP.NET Core Runtime, or publish with `--self-contained`. Applications for the old .NET Framework are not supported.

### Python application

1. Install Python for all users, and put the packages in a virtual environment in the folder of the application:

   ```bash
   python -m venv .venv
   .venv/bin/pip install -r requirements.txt      # Windows: .venv\Scripts\pip
   ```

2. Let the application listen on the port in the environment variable `PORT`. For example, with Flask:

   ```python
   app.run(port=int(os.environ["PORT"]))
   ```

3. Choose **Add Website...** and select the folder. Modern IIS starts `app.py`, `main.py` or `server.py`.

For FastAPI and other frameworks with their own server, enter a **Start command** in the **Advanced Settings...** of the website, such as `-m uvicorn main:app --port {port}`.

### Node.js application

1. Install Node.js for all users, and run `npm install` in the folder of the application.
2. Let the application listen on `process.env.PORT`.
3. Choose **Add Website...** and select the folder. Modern IIS uses the `start` script of `package.json`, or `server.js`, `index.js` or `app.js`.

### From GitHub

1. Under **Components**, install Git and what the project needs: the .NET SDK or Node.js.
2. Choose **Add Website...**, select **GitHub repository**, and enter `owner/name`. For a private repository, first add a read-only token under **GitHub Access...**.
3. After a change, choose **Update from Repository**, or turn on **Update automatically**.

The website stays online during the build. A version that does not build or start is not used, and the data of the application is kept. A build runs code from the repository, so only add repositories you trust.

### An application that already runs elsewhere

Choose **Another web server (reverse proxy)** and enter its address, such as `http://localhost:3000`.

### HTTPS

Add a binding of type **https** and have a certificate made for the host name.

- **Let's Encrypt** needs a public domain name that points to the server, with port 80 reachable from the internet.
- **Local certificates** work on every network. Each device has to trust them once: use **Trust Local Certificates** on the server, and **Export Local Authority** for other devices.

## How it works

```mermaid
flowchart LR
    visitors(["Visitors"])
    manager["<b>Manager</b>"]
    github[("GitHub")]

    subgraph server["Modern IIS"]
        proxy["<b>Proxy</b>"]
        supervisor["<b>Supervisor</b>"]
        builder["<b>Builder</b>"]
    end

    apps["<b>Applications</b><br/>.NET, Node.js, Python"]
    static["<b>Static websites</b>"]
    upstream["<b>Other web servers</b>"]

    visitors -->|"HTTP(S)"| proxy
    manager -->|"local socket<br/>or SSH"| supervisor
    github -->|"source code"| builder
    proxy --> upstream
    proxy --> apps
    proxy --> static
    supervisor -.->|"starts and watches"| apps
    supervisor -.-> static
    supervisor -.-> proxy
    supervisor -.-> builder
```

Solid lines are traffic; dotted lines show what the supervisor starts and watches. Every application and static website has its own process and its own user.

A request arrives at the proxy, which handles HTTPS and the rules of the website, and passes it on to the process of that website. The supervisor starts every process, watches it, and starts it again when it stops. The manager is only a window on the supervisor: closing it does not affect the websites.

The proxy is built on Kestrel and [YARP](https://github.com/dotnet/yarp), the web server and reverse proxy that Microsoft develops for .NET.

| Part | Responsibility | When it stops |
|---|---|---|
| **Supervisor** | Processes, configuration, certificates and events | The system restarts it, and the websites with it |
| **Proxy** | All traffic from visitors | Restarted by the supervisor. The applications keep running |
| **Application or static website** | Answers the requests of one website | Only that website is affected |
| **Builder** | Builds websites from a repository | Only that deployment fails |
| **Manager** | The desktop application | The websites keep running |

The automated tests stop these processes on purpose to verify this behaviour.

## Performance

The same small ASP.NET Core application, hosted in different ways. Higher is better in the first two columns, and lower in the last one.

**Linux**

| Hosting | Small answers per second | 50 kB pages per second | Time of one request |
|---|---:|---:|---:|
| Kestrel directly, without a web server | 143,900 | 76,200 | 0.03 ms |
| nginx 1.28 | 87,100 | 35,800 | 0.09 ms |
| **Modern IIS** | **53,800** | **29,500** | **0.08 ms** |
| Apache 2.4 | 40,100 | 21,500 | 0.14 ms |

**Windows Server 2025**

| Hosting | Small answers per second | 50 kB pages per second | Time of one request |
|---|---:|---:|---:|
| Kestrel directly, without a web server | 61,900 | 40,500 | 0.15 ms |
| IIS, application inside IIS (in-process) | 26,200 | 20,400 | 0.26 ms |
| **Modern IIS** | **20,300** | **14,900** | **0.36 ms** |
| IIS, application next to IIS (out-of-process) | 11,300 | 4,000 | 0.58 ms |

Every web server in front costs some speed, because each request passes through one more program. In return, Modern IIS replaces an application without lost requests, and handles HTTPS, limits and logs. For most applications the difference is small: it adds a fraction of a millisecond, while a single database query often takes longer.

<details>
<summary>How this was measured</summary>

- On the test machines of GitHub with 4 processors, on 28 December 2026: [this run](https://github.com/o-tto/modern-iis/actions/runs/52272563564) for Linux and [this one](https://github.com/o-tto/modern-iis/actions/runs/52337544074) for Windows. The load generator ([bombardier](https://github.com/codesenberg/bombardier)) runs on the same machine. The machines are shared, so results differ between runs, for nginx by more than 20%. Do not compare Linux with Windows: those are different machines.
- 64 connections over HTTP/1.1 without HTTPS, and the middle of 5 rounds of 5 seconds. The last column is the average with one connection.
- On Windows, the load generator, the application and the web servers all have normal priority. An earlier version of this table did not do that, and showed IIS and Modern IIS much slower than they are.
- Every server uses its standard settings with its request log on, and nginx keeps its connections to the application open. Modern IIS writes at most 2,000 requests per second to its log, and the others write all of them.
- The limits for visitors are off in Modern IIS. **New websites start with a limit of 1,000 requests per minute for one visitor**, which would stop a test like this.

The test is in [`tests/Performance`](tests/Performance), and GitHub Actions runs it again after a change to the proxy.

</details>

## Security

- **Isolation:** every website runs as its own user without a password, comparable to application pool identities in IIS. It cannot read the server settings, certificate keys, GitHub token or the protected folders of other websites, and cannot manage the server.
- **Least privilege:** the proxy, the only part that visitors reach, and builds from GitHub each have a restricted user of their own.
- **Management:** the manager uses a local socket, and SSH for other servers. No management port is opened on the network. Only administrators and the person who installed Modern IIS have access; on Linux also members of the group `modern-iis-admins`.

Known limitations:

- .NET is included, so its security fixes arrive with a new version of Modern IIS. Keep it up to date.
- Outgoing network traffic of websites is not restricted.
- On Windows, a folder that every user may read can also be read by every website, as in IIS.
- There has been no independent security audit.

## Operations

### Updates

The manager checks for a new version once a day and shows it under **Components**. The check can be turned off in the **Help** menu. An update first verifies that the new version can read the existing configuration, makes a backup, and goes back to the previous version when the new one does not work.

### Behind another server

To let a public server forward visitors to a server in a private network, with Modern IIS on both:

1. Connect the servers with a VPN, such as WireGuard. In this example, the public server is 10.8.0.1 and the private server 10.8.0.2.
2. On the private server, add the website with http, port 8080 and its public host name. Add 10.8.0.1 under **Trusted Proxies...**, so that the application sees the real visitor.
3. On the public server, add a website of type **Another web server (reverse proxy)** with the address `http://10.8.0.2:8080`, and an https binding for the public host name.

Other reverse proxies work as well, if they pass on the `Host` header and set `X-Forwarded-For` and `X-Forwarded-Proto`.

### Files

| | Folder |
|---|---|
| Windows | `C:\ProgramData\ModernIIS` |
| Linux | `/var/lib/modern-iis` |

The configuration is in `modern-iis.json`. The other folders are `certificates`, `history`, `backups`, `sites` (websites from GitHub, including their data), `deployments` and `logs`. Keep them private, because they can contain keys and passwords. After editing the configuration by hand, choose **Configuration History > Reload File**.

### Removing Modern IIS

Choose **Remove Modern IIS...** in the **File** menu, or run `uninstall.cmd` or `uninstall.sh` in the installation folder. Websites and settings are kept.

## Documentation

The complete documentation is part of the manager and works offline: press **F1**, or choose the question mark next to a setting. The same articles are in [`src/Rath/Help`](src/Rath/Help), including [what is new](src/Rath/Help/changelog.md) in each version.

## Development

Building requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

| Task | Command |
|---|---|
| Run without installing | `run.cmd` or `./run.sh` |
| Run the tests | `dotnet test tests/ModernIIS.Tests` |
| Build the release files | `dotnet msbuild build/release.proj` |

`run.cmd` and `run.sh` are for development only: every website runs as you, without isolation. Their data is in `%LOCALAPPDATA%\ModernIIS` or `~/.local/share/modern-iis`; set `MODERNIIS_DATA` to use another folder. The Let's Encrypt test needs [Pebble](https://github.com/letsencrypt/pebble) on Linux, with its path in the variable `PEBBLE`.

A tag such as `v1.2.0` starts a release. GitHub Actions runs the tests on Windows and Linux, builds the files, and installs, updates and removes them. The version is only published when all of that succeeds.

The licenses of the components made by others are in [`THIRD-PARTY-NOTICES.txt`](THIRD-PARTY-NOTICES.txt).
