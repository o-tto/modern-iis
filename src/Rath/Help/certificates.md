# Server Certificates

A certificate proves to visitors that they are on the right website, and makes https possible. This server makes and renews its certificates itself. You can also import one.

## Which one do I need? {#kinds}

- **Let's Encrypt:** for a website on the internet with its own domain name. Free, and trusted by every browser.
- **Local certificate:** for testing, and for websites inside your home or company network. Browsers only trust it on computers where you have allowed that.
- **Your own:** a certificate that you bought or got from your organisation. See [Import](certificates#import).

You can also make a certificate while you add an https [binding](bindings#certificate). That is the easiest way.

## Host names {#hosts}

Enter every name that visitors use for the website, one per line. `example.com` and `www.example.com` are two names. A local certificate can also be for an IP address, or for all names in front of a domain, such as `*.example.com`. Let's Encrypt certificates cannot do that here.

## Let's Encrypt {#lets-encrypt}

Before Let's Encrypt gives a certificate, it visits your domain to check that it is yours. For that:

- The domain name must lead to this server from the internet.
- Port 80 must be reachable from the internet, also when the website only uses https.

While you wait, the certificate shows "Waiting for Let's Encrypt". When it does not work, **Status** shows the reason, and the server tries again by itself: first after an hour, and later with more time in between. Choose **Renew** to try at once after you solved the problem. Do not do that again and again, because Let's Encrypt blocks those who try too often.

## Let's Encrypt settings {#settings}

- **E-mail address:** optional. Only Let's Encrypt gets it, as the contact address of your account.
- **Port:** Let's Encrypt always visits port 80. Leave this at 80, unless your router sends its port 80 to another port of this computer. Then enter that other port.
- **Subscriber Agreement:** the terms of Let's Encrypt, which you have to accept once.

## Import a certificate {#import}

Choose **Import Certificate...** and select a `.pfx` or `.p12` file, or a `.pem` file that holds the certificate and its private key. A file with only the certificate does not work, because the server needs the key too.

The server cannot renew an imported certificate. Import the new one before the old one ends: when it has the same names, it takes the place of the old one, and the bindings stay.

## Trust local certificates {#trust}

Browsers warn about a local certificate until they know who made it.

- **On this computer:** choose **Trust Local Certificates** in the Actions pane. It counts for your own account. On Linux, this needs the package `libnss3-tools`.
- **On another computer or a phone:** choose **Export Local Authority...**, copy the file to that device and install it there as a trusted root certificate.

Only trust the certificates of a server that is yours. Whoever controls that server can make a certificate for any website.

## Renewal {#renewal}

Certificates that this server made are renewed by themselves when a third of their time is left. You do not have to do anything. **Renew** in the Actions pane does it now.

You can remove a certificate when no binding uses it anymore.
