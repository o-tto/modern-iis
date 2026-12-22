# Modern IIS

The IIS you remember, for modern .NET apps, on Windows and Linux. Put your published app in a folder, add a website, and it runs.

![Modern IIS Manager](docs/manager.png)

**Status: early.** It is meant for trying out, not for important sites on the internet yet: there is no installer, no request log, and on Windows apps run under your own account.

## Try it

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

- Linux: `./run.sh`
- Windows: `run.cmd`

The manager starts the server in the background, without a window. The sites keep running when you close the manager; use **Stop** under **Manage Server** to stop them. After a reboot they start again when you open the manager. To update Modern IIS, get the new code and run the script again.

Then publish an app with `dotnet publish`, choose **Add Website...** and select its publish folder. On Linux, ports below 1024 only work when the server runs as root, so use a port such as 8080 when trying it out.

## What works

- Websites for ASP.NET Core apps, with several bindings per site (address, port, host name, `*.example.com`)
- One application pool per site: its own process, with start, stop and recycle
- Recycling without losing requests: the new process takes over before the old one stops
- Crash recovery, and rapid-fail protection when an app keeps crashing
- HTTPS with free Let's Encrypt certificates, renewed automatically, or with local certificates for development and private networks
- Static sites, including single-page apps, and an optional redirect from http to https
- Configuration history: undo any change, or go back to an earlier version
- Sites straight from GitHub: build, update and go back to an earlier version from the manager
- Reverse proxy sites that pass their visitors to another server
- Requests and average response time of the last minute, hour, day and week, for the server and per site
- Environment variables per pool, plus those in the app's `web.config`
- Live console output, events and worker processes in the manager

## HTTPS

Choose type **https** in a binding, then pick an existing certificate or have a new one made for the host name.

- **Let's Encrypt** needs a public domain that points to your machine, with port 80 reachable from the internet. Port 80 may be forwarded to another port; set that port in **Server Certificates > Let's Encrypt Settings**. Wildcards are not supported yet.
- **Local certificates** work everywhere, but browsers only accept them after **Server Certificates > Trust Local Certificates**. On Linux this needs `libnss3-tools`. For a phone or another computer, use **Export Local Authority** and install that file there. Command-line tools such as `curl` on Linux use the system's own list instead: copy the file to `/usr/local/share/ca-certificates/` and run `sudo update-ca-certificates`.

## Sites from GitHub

Choose **GitHub repository** in **Add Website...** and enter `owner/name`. This machine needs `git` and the .NET SDK, or Node.js for a repository that only holds a front end. After you merge something, choose **Update from Repository**.

- The project is found automatically: the only ASP.NET Core project, or else a `package.json` with a build script, or else an `index.html`. If there are more, choose one in **Deployment Settings**. A front end next to an ASP.NET Core project has to be built by that project.
- The site stays available during the build. Visitors only wait while the files are replaced and the app starts.
- A version that does not build is not installed. When a new version does not start, the previous one is put back.
- Files that the app made itself, such as a database or uploads, stay. So do files that you changed on the server, such as `appsettings.json`; the build log lists them. Going back to an earlier version does not undo changes to a database.
- Private repositories need a token that can only read them: **GitHub Access** on the server page. Without one, git uses your own login if it has it.
- A build runs code from the repository. As root on Linux it runs as the restricted account `modern-iis-build`; otherwise it runs under your own account. Only add repositories you trust.

## Behind another server

Say the server `datacenter` receives the visitors, and the app runs on the server `home`. Both run Modern IIS.

1. Connect them with a VPN such as WireGuard, so that nothing at home has to be open to the internet. Say `datacenter` is 10.8.0.1 and `home` is 10.8.0.2.
2. On `home`, add the website as usual, for example with http, port 8080 and host name `shop.example.com`. Then add 10.8.0.1 to **Trusted Proxies** on the server page. Without that, the app sees `datacenter` as the visitor.
3. On `datacenter`, add a website with the content **Another web server (reverse proxy)**, the address `http://10.8.0.2:8080`, and an https binding for `shop.example.com` with a Let's Encrypt certificate.

Without a VPN, use https between the servers and let the firewall of `home` accept only `datacenter`. With a local certificate for `shop.example.com` on `home`, use **Export Local Authority** there and choose that file in the website on `datacenter`.

Other reverse proxies work too, if they pass on the `Host` header and set `X-Forwarded-For` and `X-Forwarded-Proto`.

## Who does what

| Module | Role |
|---|---|
| **Karen** | The supervisor. Starts everything and watches it. |
| **Runkle** | The proxy. Everything from the outside goes through him. |
| **Hank** | Your app. Self-destructs now and then, and always gets another chance. |
| **Becca** | The configuration everybody answers to. |
| **Abby** | The lawyer: certificates and trust. |
| **Atticus** | Performs the same show every night: serves static sites. |
| **Ashby** | The producer: turns a repository into a running site. |
| **Rath** | The manager window: you run the show from here. |

When Hank crashes, only his site is affected. When Runkle crashes, the apps keep running. When Karen dies, nothing is left behind, and she starts cleanly again. `tests/ModernIIS.Tests/IsolationTests.cs` kills each of them to prove it.

## Where things are

Everything is in one folder; the configuration is `modern-iis.json`.

| | Folder |
|---|---|
| Linux, normal user | `~/.local/share/modern-iis` |
| Linux, root | `/var/lib/modern-iis` |
| Windows | `%LOCALAPPDATA%\ModernIIS` |

Certificates and their keys are in `certificates`, earlier configurations in `history`. Keep both private: old configurations contain your environment variables too. Sites from GitHub are in `sites`, including the data of the apps, so include that folder in your backup. `deployments` only holds source code, earlier versions and build logs. `logs` holds the events of the last two weeks.

Set `MODERNIIS_DATA` to use another folder. After editing the file by hand, choose **Configuration History > Reload File**.

As root on Linux, Karen creates three restricted accounts: `modern-iis-app` for the apps, `modern-iis-proxy` for the proxy and `modern-iis-build` for builds. Members of the group `modern-iis-admins` may use the manager. They can run any program as `modern-iis-app`, so only add people you trust.

## Tests

```bash
dotnet test tests/ModernIIS.Tests
```

The Let's Encrypt test runs against [Pebble](https://github.com/letsencrypt/pebble) when the variable `PEBBLE` holds the path of that program (Linux only).

## Next

Request logs, scheduled and memory-based recycling and a command-line tool. After that: rewrite rules, alerts and installers.
