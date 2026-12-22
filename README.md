# Modern IIS

The IIS you remember, for modern .NET apps, on Windows and Linux. Put your published app in a folder, add a website, and it runs.

![Modern IIS Manager](docs/manager.png)

**Status: early.** This is milestone 2. It is meant for trying out, not for important sites on the internet yet: there is no installer, no request log, and on Windows apps run under your own account.

## Try it

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

- Linux: `./run.sh`
- Windows: `run.cmd`

Then publish an app with `dotnet publish`, choose **Add Website...** and select its publish folder. On Linux, ports below 1024 only work when the server runs as root, so use a port such as 8080 when trying it out.

## What works

- Websites for ASP.NET Core apps, with several bindings per site (address, port, host name, `*.example.com`)
- One application pool per site: its own process, with start, stop and recycle
- Recycling without losing requests: the new process takes over before the old one stops
- Crash recovery, and rapid-fail protection when an app keeps crashing
- HTTPS with free Let's Encrypt certificates, renewed automatically, or with local certificates for development and private networks
- Static sites, including single-page apps, and an optional redirect from http to https
- Configuration history: undo any change, or go back to an earlier version
- Environment variables per pool, plus those in the app's `web.config`
- Live console output, events and worker processes in the manager

## HTTPS

Choose type **https** in a binding, then pick an existing certificate or have a new one made for the host name.

- **Let's Encrypt** needs a public domain that points to your machine, with port 80 reachable from the internet. Port 80 may be forwarded to another port; set that port in **Server Certificates > Let's Encrypt Settings**. Wildcards are not supported yet.
- **Local certificates** work everywhere, but browsers only accept them after **Server Certificates > Trust Local Certificates**. On Linux this needs `libnss3-tools`. For a phone or another computer, use **Export Local Authority** and install that file there. Command-line tools such as `curl` on Linux use the system's own list instead: copy the file to `/usr/local/share/ca-certificates/` and run `sudo update-ca-certificates`.

## Who does what

| Module | Role |
|---|---|
| **Karen** | The supervisor. Starts everything and watches it. |
| **Runkle** | The proxy. Everything from the outside goes through him. |
| **Hank** | Your app. Self-destructs now and then, and always gets another chance. |
| **Becca** | The configuration everybody answers to. |
| **Abby** | The lawyer: certificates and trust. |
| **Atticus** | Performs the same show every night: serves static sites. |
| **Rath** | The manager window: you run the show from here. |

When Hank crashes, only his site is affected. When Runkle crashes, the apps keep running. When Karen dies, nothing is left behind, and she starts cleanly again. `tests/ModernIIS.Tests/IsolationTests.cs` kills each of them to prove it.

## Where things are

Everything is in one folder; the configuration is `modern-iis.json`.

| | Folder |
|---|---|
| Linux, normal user | `~/.local/share/modern-iis` |
| Linux, root | `/var/lib/modern-iis` |
| Windows | `%LOCALAPPDATA%\ModernIIS` |

Certificates and their keys are in `certificates`, earlier configurations in `history`. Keep both private: old configurations contain your environment variables too.

Set `MODERNIIS_DATA` to use another folder. After editing the file by hand, choose **Configuration History > Reload File**.

As root on Linux, Karen creates two restricted accounts: `modern-iis-app` for the apps and `modern-iis-proxy` for the proxy. Members of the group `modern-iis-admins` may use the manager. They can run any program as `modern-iis-app`, so only add people you trust.

## Tests

```bash
dotnet test tests/ModernIIS.Tests
```

The Let's Encrypt test runs against [Pebble](https://github.com/letsencrypt/pebble) when the variable `PEBBLE` holds the path of that program (Linux only).

## Next

Request logs, scheduled and memory-based recycling, deployment with rollback and a command-line tool. After that: rewrite rules, alerts and installers.
