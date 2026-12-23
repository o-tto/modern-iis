# Security

## Every website has its own user {#users}

When Modern IIS is installed, every website runs as its own user, without a password, just like the application pools of IIS. On Windows that is `Modern IIS\` with the name of the application pool, and on Linux a name that begins with `modern-iis-`. **Worker Processes** shows it.

A website can write in its own folder, use temporary files, open databases and call other servers. It cannot read the settings of the server, the keys of the certificates or the GitHub token, and it cannot manage the server.

## Access to folders {#folders}

When you add a website, the manager asks to give its user access to the folder. An app may change the files in its folder, and static files can only be read.

A website that needs another folder too, such as one for uploads, gets no access by itself. Give it to the user of the website, in the way that is normal for your system.

On Windows, there is one thing to know: a folder that every user of the computer may read, such as a new folder directly in `C:\`, can also be read by every website. Do not keep passwords there.

## Who can manage the server {#managers}

The manager works on the computer itself. From another computer it only works through SSH, for people who may sign in there: see [Connections](connections). Nothing else is open on the network. Administrators and the person who installed Modern IIS can use it. On Linux, members of the group `modern-iis-admins` can too. They decide which programs run here, so only add people you trust.

## Advice for a server on the internet {#advice}

- Install [updates](components#update) soon, for Modern IIS and for your own apps.
- Use https, and [redirect http visitors](websites#redirect) to it.
- Close websites that are not for everybody with [IP address restrictions](ip-restrictions), or keep them behind a VPN.
- Turn on [Shut out attackers](limits#attackers).
- Make [backups](backup).
- Run the **Security Check** of each website.

## Security check {#check}

**Security Check** in the Actions pane of a website looks at https, the headers, the user, the version of .NET and the limits. A point with a ! is advice, and not always needed. The check does not look for mistakes in the app itself.

## Safe headers {#headers}

Some headers tell browsers to be careful with a website. **Add Safe Headers** in the security check adds these, and you can change them later under [HTTP Headers](http-headers):

- **X-Content-Type-Options** keeps a browser from treating a file as something else.
- **Referrer-Policy** keeps the addresses of your pages away from other websites.
- **X-Frame-Options** keeps other websites from showing yours inside theirs. Remove it when that is what you want.
- **Strict-Transport-Security** makes browsers only use https for this website, for a year. Only added when the website uses https.

**Content-Security-Policy** says where a page may load scripts from. A wrong one breaks a website, so the maker of the website has to write it.

## .NET versions {#dotnet}

Every version of .NET gets security updates for a few years only. After that, an app has to be built for a newer one. In most projects that is one line in the project file, `TargetFramework`, followed by a test.
