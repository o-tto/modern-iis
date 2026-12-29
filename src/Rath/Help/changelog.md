# What's new

The version you have is under **Help > About Modern IIS**. How to update is explained in [Components](components#update).

## Version 0.7.0 {#v0-7-0}

For a server that runs without anybody looking:

- [Daily backup](backup#daily), also to another disk. The last ones are kept.
- [Watch Addresses](watch) tells you when a website or another server no longer answers.
- A [notification](notifications#disk) when a disk is almost full.
- A [notification](notifications#versions) when there is a new version of Modern IIS. Turn it off under **Notifications**.
- A notification that cannot be sent is tried again for a day, instead of getting lost.

## Version 0.6.3 {#v0-6-3}

- [Dark mode](getting-started#dark): choose **View > Dark Mode**. The classic light look stays the default.
- **CPU** and **Memory** of a website include [the programs that its app starts](monitoring#programs), such as `ffprobe`. The page of the website shows which ones run now. The [memory limit](application-pools#memory) still counts only the app itself.
- The proxy does less work for every request.
- On Windows, an update from a repository no longer fails when another program, such as a virus scanner, has a file of the build before it open for a moment.

## Version 0.6.2 {#v0-6-2}

- A list keeps the order that you choose with a click on a column, also when its numbers change. Before, it went back after a second.
- Numbers, times and sizes are sorted by their value: 9% comes before 100%, and 900 ms before 1.2 s.

## Version 0.6.1 {#v0-6-1}

- **Add Website** asks who can visit the website: everybody, or [only the home network](ip-restrictions#home). That also refuses visitors that another server passes on. Websites that you already have do not change.
- **Open the Firewall** opens the port of such a website only for the home network, and **Why Doesn't It Work?** understands a firewall that lets in some addresses.
- Before a website from GitHub is added, the server checks that it can [read the repository](github#needs) and has the programs for the build.
- The charts show the [typical response time](monitoring#charts) next to the average, so that a few slow requests no longer hide how fast a website is.
- Live images and other connections that stay open no longer count in response times and **Slowest Pages**.

## Version 0.6.0 {#v0-6-0}

- The page of the server shows [all websites in one table](monitoring#overview), with their status, requests, response time, failures, processor and memory. Above it is how full and busy the computer is.
- The page of a website shows [how visitors reach it](monitoring#diagram): the way of a request, and what is set up at every step.
- New websites start with [safe settings](security#new) that fit their type. Websites that you already have do not change; **Security Check > Use Safe Settings** does the same for them.
- **Limits** has a limit for [one visitor at the same moment](limits#visitor). A visitor who goes on far beyond the limit loses the connection.
- One address can have at most 1000 open connections with the server. [Trusted proxies](trusted-proxies) are not counted.
- The request logs of a website never take more than 1 GB together.
- Old and unsafe versions of https (TLS 1.0 and 1.1) are refused on every system.
- Visitors see `Server: MIIS`, and not what an app was made with.

## Version 0.5.1 {#v0-5-1}

- On Linux, visitors now get every certificate that the issuer supplied. Without the last one, older phones and programs did not trust some websites with a Let's Encrypt certificate.

## Version 0.5.0 {#v0-5-0}

- [Connections](connections): manage Modern IIS on other Linux servers from one window, over SSH. The manager can also install and update it there.

## Version 0.4.1 {#v0-4-1}

- Works on Linux computers with an ARM processor, such as a Raspberry Pi. They have their own file, `ModernIIS-arm64`.
- Works on Fedora: **Components** installs programs with dnf, and **Open the Firewall** knows the firewall of Fedora.
- This page, and the licenses of all parts, are in the program.
- Explains the name: IIS stands for Integrated Internet Services here.

## Version 0.4.0 {#v0-4-0}

- A logo, on the program, the windows and in the menu of Linux.
- The process of a website has the name of its application pool, such as `ModernIIS.Shop`.
- The page of a website shows its [status](websites#status) from the click on **Start** until the start page answers.
- An explanation of all [processes and module names](modules).
- When a website does not start, the manager names the error instead of a line of code.

## Version 0.3.0 {#v0-3-0}

- [Sign-in](sign-in) with a password, or with an account of Google, Microsoft or GitHub.
- [Redirects](redirects), own [error pages](error-pages), a maintenance page and [limits](limits), also to shut out attackers.
- Node.js and Python apps, and several apps under one website.
- [Scheduled tasks](tasks), [notifications](notifications), a [status page](status-page) and [dynamic DNS](dynamic-dns).
- Live requests, slowest pages, grouped errors, and processor and memory per app.
- **Why Doesn't It Work?** and a [security check](security) for each website.
- A [backup](backup) of everything in one encrypted file.
- Automatic updates of websites from GitHub, and a test version that you put in use with one click.
- Recycling at a fixed time or because of memory, and apps that sleep when nobody visits.
- Import of existing certificates.

## Version 0.2.0 {#v0-2-0}

- A short description next to every setting, with a question mark that opens the right part of this help. F1 does the same.

## Version 0.1.0 {#v0-1-0}

- The first version: websites, application pools, https, sites from GitHub, a reverse proxy, a user for every website, and an installer that keeps your settings.
