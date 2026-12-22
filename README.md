# Modern IIS

The IIS you remember, for modern .NET apps, on Windows and Linux. Put your published app in a folder, add a website, and it runs.

![Modern IIS Manager](docs/manager.png)

**Status: early.** This is milestone 1. It is meant for trying out on your own machine, not for the internet yet: there is no HTTPS, and on Windows apps run under your own account.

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
- Environment variables per pool, plus those in the app's `web.config`
- Live console output, events and worker processes in the manager

## Who does what

| Module | Role |
|---|---|
| **Karen** | The supervisor. Starts everything and watches it. |
| **Runkle** | The proxy. Everything from the outside goes through him. |
| **Hank** | Your app. Self-destructs now and then, and always gets another chance. |
| **Becca** | The configuration everybody answers to. |
| **Rath** | The manager window: you run the show from here. |

When Hank crashes, only his site is affected. When Runkle crashes, the apps keep running. When Karen dies, nothing is left behind, and she starts cleanly again. `tests/ModernIIS.Tests/IsolationTests.cs` kills each of them to prove it.

## Where things are

Everything is in one folder; the configuration is `modern-iis.json`.

| | Folder |
|---|---|
| Linux, normal user | `~/.local/share/modern-iis` |
| Linux, root | `/var/lib/modern-iis` |
| Windows | `%LOCALAPPDATA%\ModernIIS` |

Set `MODERNIIS_DATA` to use another folder. Stop the server before editing the file by hand.

As root on Linux, Karen creates two restricted accounts: `modern-iis-app` for the apps and `modern-iis-proxy` for the proxy. Members of the group `modern-iis-admins` may use the manager. They can run any program as `modern-iis-app`, so only add people you trust.

## Tests

```bash
dotnet test tests/ModernIIS.Tests
```

## Next

HTTPS with Let's Encrypt and local certificates, static sites and configuration undo. After that: request logs, deployment with rollback, a command-line tool, rewrite rules, alerts and installers.
