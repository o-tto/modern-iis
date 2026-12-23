<img src="src/Rath/Logo/logo.svg" width="96" alt="The logo of Modern IIS">

# Modern IIS

**Modern Integrated Internet Services**: web hosting the way you remember it, for modern .NET apps, on Windows and Linux. Put your published app in a folder, add a website, and it runs.

![Modern IIS Manager](docs/manager.png)

> In this project, **IIS stands for Integrated Internet Services**. It is not the Internet Information Services of Microsoft, but it is inspired by it, and made by a fan. This project is not made, supported or approved by Microsoft, and contains no code of their IIS. Microsoft, Windows and Internet Information Services are names of Microsoft.

**Status: a young project.** It is made for real use: your own sites and apps, at home, in a company network or on a server on the internet. The part that faces the internet is built on Kestrel and YARP, the web server and reverse proxy that Microsoft makes for .NET. The program around it is new, so do not start with a site that a business depends on. See [Safety](#safety) for what it protects and what is still missing.

## Install

There is one file for your system: Windows, or Linux with systemd, such as Linux Mint, Ubuntu or Fedora. Nothing else is needed; .NET is inside.

- **Windows:** open `ModernIIS.exe`.
- **Linux:** open `ModernIIS`, or `ModernIIS-arm64` on a computer with an ARM processor, such as a Raspberry Pi. After a download, first allow it to run: right-click, **Properties > Permissions**, or `chmod +x` and the name of the file.

The manager opens at once and shows **Components**: what is installed and what is running. Choose **Install** next to the server, and give permission once. It tells where everything goes, and whether it updates something that is already there, before it does anything. In a terminal, `ModernIIS --install` does the same. The server then runs in the background and starts together with the computer, before anybody signs in. The manager is in the menu of your system, so you can delete the file.

Git, the .NET SDK and Node.js are only needed to build sites from GitHub. The same page installs them for you.

**Update:** the manager looks for a new version once a day and shows it under **Components**. Choose **Update** there, or download the new file and open it. The daily look can be turned off in the **Help** menu.

Your settings are safe during an update:

- Before anything stops, the new version checks that it can read them. If not, nothing changes.
- A copy of the settings and certificates is kept in the folder `backups`.
- When the new version does not work, the old one and its settings are put back by themselves.
- An older version never replaces a newer one.

**Remove:** choose **Remove Modern IIS...** under **Components** or in the **File** menu, use the apps in the settings of Windows, or open `uninstall.cmd` (Windows) or `uninstall.sh` (Linux) in the installation folder. Sites and settings stay on the computer.

**Help:** press F1, or choose the blue question mark next to a field, page or window. The help is inside the program, so it also works without internet. Its articles are in `src/Rath/Help`.

Good to know:

- Every site runs as its own user, which cannot open your files. The manager asks to give it access to the folder of each new site. Apps may write in their folder; static sites are only read.
- Whoever installs it can use the manager as a normal user.
- Sites that you made with `run.cmd` or `run.sh` are copied when you install.
- On Windows, the firewall keeps other computers out until you allow them: choose **Open the Firewall** on the page of a site, or run this as administrator: `netsh advfirewall firewall add rule name="Modern IIS" dir=in action=allow program="C:\Program Files\Modern IIS\server\ModernIIS.Runkle.exe"`

## Safety

The installed server works like IIS with its application pools:

- **Every site has its own user**, without a password: `Modern IIS\<pool>` on Windows, `modern-iis-<pool>-<number>` on Linux. **Worker Processes** shows it. A site that is broken into cannot read the settings, the certificate keys, the GitHub token or the folders of other sites, and cannot manage the server.
- **Apps can do their normal work**: write in their own folder, use temporary files, open databases and call other servers.
- **The proxy**, which is the only part that visitors reach, has its own restricted user too. So do builds from GitHub.
- **The manager** talks to the server inside the computer, and to other servers only through SSH. Nothing extra listens on the network. Only administrators and the person who installed it can use it.

One thing to know: a folder that every user of the computer may read, such as a new folder directly in `C:\`, can on Windows also be read by every site, just as with IIS. Keep passwords out of such folders, or close them.

Not there yet:

- Automatic security fixes: .NET is inside Modern IIS, so the updates of Windows or Linux do not renew it. Each fix in .NET needs a new version of Modern IIS, so keep it up to date
- Limits on what a site may reach in your network
- A review of the security by somebody from outside
- A signature on the downloaded file, so Windows warns about an unknown publisher

With `run.cmd` or `run.sh` nothing is separated: everything runs as you. That is for development only.

## Build it yourself

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

- `dotnet msbuild build/release.proj` makes all files, in the folder `release`.
- To publish a version, push a tag: `git tag v1.2.0`, then `git push origin v1.2.0`. GitHub tests it, makes the files, and installs, updates and removes them on Windows and Linux. Only when all of that works, they appear under **Releases**. The button **Run workflow** does the same without publishing.
- `run.cmd` or `./run.sh` runs it without installing, for working on Modern IIS itself. The sites stop when you sign out.

## What works

- Websites for ASP.NET Core apps, with several bindings per site (address, port, host name, `*.example.com`)
- One application pool per site: its own process, with start, stop and recycle
- Recycling without losing requests: the new process takes over before the old one stops
- Crash recovery, and rapid-fail protection when an app keeps crashing
- HTTPS with free Let's Encrypt certificates, renewed automatically, or with local certificates for development and private networks
- Static sites, including single-page apps, and an optional redirect from http to https
- Configuration history: undo any change, or go back to an earlier version
- Sites straight from GitHub: build, update and go back to an earlier version from the manager
- Reverse proxy sites, with one or more servers behind them: taking turns, least busy or failover, health checks and sticky sessions
- Path rules: send a part of a site, such as `/api`, to another server
- HTTP headers and IP address restrictions per site
- Requests and average response time of the last minute, hour, day and week, for the server and per site
- Environment variables per pool, plus those in the app's `web.config`
- Node.js and Python apps, and several apps under one site
- Sign-in with a password, or with an account of Google, Microsoft or GitHub
- Redirects, own error pages, a maintenance page, and limits per site: upload, speed, requests per visitor, memory
- Shutting out attackers, and a security check per site
- Live requests, slowest pages, grouped errors, and processor and memory per app. All requests are logged in the format of IIS
- **Why Doesn't It Work?**: checks the ports, app, domain name, certificate and firewall
- Automatic updates from GitHub, and a test version of a site that you put in use with one click
- Scheduled tasks, health checks, daily recycling, and apps that sleep when nobody visits
- Notifications by e-mail or on your phone, and a status page
- Backup of everything in one encrypted file, also to move to another computer
- Dynamic DNS, a temporary address to share a site, QR codes, and dropping a folder or zip file on the window
- Several servers in one window: manage, install and update Modern IIS on other Linux servers over SSH
- Live console output, events and worker processes in the manager

## What to put in a site

| You have | Choose | Folder |
|---|---|---|
| Plain HTML | Folder on this machine | the folder with `index.html` |
| Vue, React, Angular or Svelte | Folder on this machine | the result of `npm run build`, usually `dist`. Turn on **Single-page app** in Basic Settings if it has its own addresses |
| ASP.NET Core: Razor, MVC, Blazor, or an API with a front end inside | Folder on this machine | the result of `dotnet publish` |
| Source code of any of these | GitHub repository | found and built for you |
| A Node.js or Python app | Folder on this machine | the folder with `package.json` or `app.py` |
| Something that already runs on its own port | Another web server (reverse proxy) | its address, such as `http://localhost:3000` |

A front end and an API that are separate can share one site: add the front end as a site, and a path rule that sends `/api` to the API.

## HTTPS

Choose type **https** in a binding, then pick an existing certificate or have a new one made for the host name.

- **Let's Encrypt** needs a public domain that points to your machine, with port 80 reachable from the internet. Port 80 may be forwarded to another port; set that port in **Server Certificates > Let's Encrypt Settings**. Wildcards are not supported yet.
- **Local certificates** work everywhere, but browsers only accept them after **Server Certificates > Trust Local Certificates**. On Linux this needs `libnss3-tools`. For a phone or another computer, use **Export Local Authority** and install that file there. Command-line tools such as `curl` on Linux use the system's own list instead: copy the file to `/usr/local/share/ca-certificates/` and run `sudo update-ca-certificates`.

## Sites from GitHub

Choose **GitHub repository** in **Add Website...** and enter `owner/name`. This machine needs `git` and the .NET SDK, or Node.js for a repository that only holds a front end. After you merge something, choose **Update from Repository**, or turn on **Update automatically**.

- The project is found automatically: the only ASP.NET Core project, or else a `package.json` with a build script, or else an `index.html`. If there are more, choose one in **Deployment Settings**. A front end next to an ASP.NET Core project has to be built by that project.
- The site stays available during the build. Visitors only wait while the files are replaced and the app starts.
- A version that does not build is not installed. When a new version does not start, the previous one is put back.
- Files that the app made itself, such as a database or uploads, stay. So do files that you changed on the server, such as `appsettings.json`; the build log lists them. Going back to an earlier version does not undo changes to a database.
- Private repositories need a token that can only read them: **GitHub Access** on the server page. Only with `run.cmd` or `run.sh` can git use your own login instead.
- A build runs code from the repository. The installed server does that with a restricted user that only does builds. With `run.cmd` or `run.sh` it is your own account. Only add repositories you trust.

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

The process of a site carries the name of its application pool, such as `ModernIIS.Shop`; see `ProgramNames.cs`. The help explains all names under **Processes and module names**.

The licenses of the parts that others made are in `THIRD-PARTY-NOTICES.txt`, which is also in the installation folder, under `server`.

The logo is `src/Rath/Logo/logo.svg`; `logo.ico` and `logo.png` are made from it.

When Hank crashes, only his site is affected. When Runkle crashes, the apps keep running. When Karen dies, nothing is left behind, and she starts cleanly again. `tests/ModernIIS.Tests/IsolationTests.cs` kills each of them to prove it.

## Where things are

Everything is in one folder; the configuration is `modern-iis.json`.

| | Folder |
|---|---|
| Linux, `run.sh` | `~/.local/share/modern-iis` |
| Linux, installed | `/var/lib/modern-iis` |
| Windows, installed | `C:\ProgramData\ModernIIS` |
| Windows, `run.cmd` | `%LOCALAPPDATA%\ModernIIS` |

Certificates and their keys are in `certificates`, earlier configurations in `history`, and copies from before each update in `backups`. Keep both private: old configurations contain your environment variables too. Sites from GitHub are in `sites`, including the data of the apps, so include that folder in your backup. `deployments` only holds source code, earlier versions and build logs. `logs` holds the events of the last two weeks.

On Windows, changing files in the folder of the installed server needs administrator rights.

Set `MODERNIIS_DATA` to use another folder. After editing the file by hand, choose **Configuration History > Reload File**.

On Linux, members of the group `modern-iis-admins` may use the manager. They decide which programs run as a site, so only add people you trust. The users of sites stay after you remove a site or the server, so that their files never end up with somebody else. Remove one with `sudo userdel`.

## Tests

```bash
dotnet test tests/ModernIIS.Tests
```

The Let's Encrypt test runs against [Pebble](https://github.com/letsencrypt/pebble) when the variable `PEBBLE` holds the path of that program (Linux only).

## Next

Request logs, scheduled and memory-based recycling and a command-line tool. After that: rewrite rules and alerts.
