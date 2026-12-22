# Security

## Every website has its own user {#users}

When Modern IIS is installed, every website runs as its own user, without a password, just like the application pools of IIS. On Windows that is `Modern IIS\` with the name of the application pool, and on Linux a name that begins with `modern-iis-`. **Worker Processes** shows it.

A website can write in its own folder, use temporary files, open databases and call other servers. It cannot read the settings of the server, the keys of the certificates or the GitHub token, and it cannot manage the server.

## Access to folders {#folders}

When you add a website, the manager asks to give its user access to the folder. An app may change the files in its folder, and static files can only be read.

A website that needs another folder too, such as one for uploads, gets no access by itself. Give it to the user of the website, in the way that is normal for your system.

On Windows, there is one thing to know: a folder that every user of the computer may read, such as a new folder directly in `C:\`, can also be read by every website. Do not keep passwords there.

## Who can manage the server {#managers}

The manager only works on the computer itself, not over the network. Administrators and the person who installed Modern IIS can use it. On Linux, members of the group `modern-iis-admins` can too. They decide which programs run here, so only add people you trust.

## Advice for a server on the internet {#advice}

- Install [updates](components#update) soon, for Modern IIS and for your own apps.
- Use https, and [redirect http visitors](websites#redirect) to it.
- Close websites that are not for everybody with [IP address restrictions](ip-restrictions), or keep them behind a VPN.
- Make backups. See [Where are my files?](components#files).

Modern IIS does not limit the number of requests per visitor or the memory of a website, and it keeps no log of all requests.
