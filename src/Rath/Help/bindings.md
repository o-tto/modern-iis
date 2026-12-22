# Bindings

A binding is an address where visitors find a website. It combines a type, an IP address, a port and a host name. A website can have several, for example one for http and one for https. No two websites can have the same combination.

## Type {#type}

- **http:** not encrypted. Fine on your own network and for testing.
- **https:** encrypted, and needs a certificate. Use it for everything on the internet.

One port is either for http or for https, for all websites on the server together.

## IP address {#address}

The address of this computer where the website listens. **All Unassigned** means every address, and is almost always right.

Choose `127.0.0.1` for a website that may only be opened on this computer itself. Choose another address only when this computer has several and the website should use one of them.

## Port {#port}

Browsers use port 80 for http and port 443 for https by themselves. With any other port, visitors must type it: `http://server:8080`.

When another program already uses the port, the website shows a problem after you save it. Choose another port, or stop that program. On Windows, the old IIS often uses port 80.

## Host name {#host}

The name that visitors type, such as `www.example.com`. With host names, many websites can share port 80 and 443: the server looks at the name to choose the website.

- **Leave it empty** to answer to every name and IP address.
- **Use a star** to cover all names in front of a domain: `*.example.com` covers `shop.example.com`, but not `example.com` itself.
- The most exact name wins: `shop.example.com` goes before `*.example.com`, and that goes before an empty host name.

The name must also lead to this server. For the internet, make a DNS record at your domain provider. To try a name on one computer only, add it to the `hosts` file of that computer.

## SSL certificate {#certificate}

Only for https. The certificate must be valid for the host name.

- **New certificate from Let's Encrypt:** free, and trusted by every browser. The host name must be public and lead to this server.
- **New local certificate:** works at once and for every name, but browsers only trust it after an extra step.
- **An existing one:** choose it by name.

See [Server Certificates](certificates) for both kinds.
