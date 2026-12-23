# Troubleshooting

**Why Doesn't It Work?** in the Actions pane of a website looks at everything below by itself, and says what to do.

You can also look yourself. Start on the page of the website: when something is wrong, the reason is in red under the title. **Console Output** shows what the app says itself, and **Event Log** what the server did.

## What the error page means {#errors}

- **401 Unauthorized:** the visitor has to [sign in](sign-in).
- **403 Forbidden:** the visitor is not in the [IP address restrictions](ip-restrictions), or was [shut out](limits#attackers).
- **413 Content Too Large and 429 Too Many Requests:** the visitor is over one of the [limits](limits).
- **404 Not Found, "No website on this server is configured for this address":** no started website has a [binding](bindings) for this name and port. Check the host name, and whether the website is stopped.
- **404 Not Found, "The requested file does not exist":** the website works, but this file is not in its folder. For a front end with its own addresses, turn on [Single-page app](websites#spa).
- **502 Bad Gateway:** the app stopped while it was answering, or the other server cannot be reached.
- **503 Service Unavailable:** the application pool is stopped, or the app does not start. See below.
- **504 Gateway Timeout:** the app or the other server took too long. See [Time limit](reverse-proxy#timeout).
- **508 Loop Detected:** a reverse proxy website forwards to itself. Check the address of the other server.

Another error page than these comes from the app itself.

## The server cannot open the folder {#access}

Every website has its own user, which needs access to its folder. Open **Basic Settings...** and choose **OK**; the manager offers to give it. See [Access to folders](security#folders).

## The app does not start {#start}

1. Open the page of the website and read the text in red.
2. Open **Console Output** for the messages of the app.
3. Solve the problem, and choose **Start** in the Actions pane.

Common reasons:

- **The folder holds source code:** run `dotnet publish` and choose the publish folder.
- **The .NET runtime is missing:** install the version that the text names.
- **The user has no access to the folder:** open **Basic Settings...** and choose **OK**. The manager offers to give it access.
- **The app did not answer on its assigned port:** remove `Kestrel:Endpoints` from its `appsettings.json`, because the server chooses the port.
- **A setting is missing:** an app that works on your own computer often needs [environment variables](application-pools#variables) here, such as a connection string.

## Visitors on other computers cannot reach the site {#unreachable}

When the website works on this computer but not from another one, the firewall usually keeps visitors out.

Choose **Open the Firewall** in the Actions pane of the website. For a website that is [only for the home network](ip-restrictions#home), it opens the port only there. When the server is not installed, or you prefer to do it yourself, open a command prompt as administrator on Windows and run this once:

    netsh advfirewall firewall add rule name="Modern IIS" dir=in action=allow program="C:\Program Files\Modern IIS\server\ModernIIS.Runkle.exe"

On Linux Mint and Ubuntu, when the firewall is on:

    sudo ufw allow 80,443/tcp

On Fedora:

    sudo firewall-cmd --permanent --add-port=80/tcp --add-port=443/tcp
    sudo firewall-cmd --reload

Also check these:

- The binding uses **All Unassigned**, and not `127.0.0.1`.
- The host name leads to this server.
- The router forwards ports 80 and 443 to this server, for visitors from the internet.

## What the app says {#output}

An app writes its problems to its console. Open **Errors** on the page of the website for the errors, with the same ones put together, or **Console Output** for everything.

## The domain name leads somewhere else {#dns}

A name such as `www.example.com` needs a DNS record at your domain provider.

1. Find the internet address of your network. The check of the website shows it.
2. Make an **A** record for the name, with that address.
3. Wait. It can take from a few minutes to a day before everybody sees the change.

When your address changes now and then, use [Dynamic DNS](dynamic-dns). When the name leads to a service in front of your server, such as Cloudflare, another address is normal.

## The browser warns about the certificate {#certificate}

- **For a local certificate** that is normal, until you [trust it](certificates#trust) on that computer.
- **For Let's Encrypt,** look at **Status** in **Server Certificates**. The certificate may not have arrived yet.

## The port is already in use {#port}

Another program listens on that port. On Windows that is often the old IIS: stop its service **World Wide Web Publishing Service**. On Linux it is often Apache or nginx. You can also give the website another port, with **Bindings...** in the Actions pane.
