# What's new

The version you have is under **Help > About Modern IIS**. How to update is explained in [Components](components#update).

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
