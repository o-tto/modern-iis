# Dynamic DNS

At home, your internet provider can change your address at any time. Your domain name then leads to the wrong place. With dynamic DNS, the server looks at the address every 5 minutes, and tells your domain provider when it has changed.

To find its own address, the server asks the public service `api.ipify.org`.

## Provider {#provider}

Choose yours to fill in the address below. For another one, choose **Another provider** and look on its website for the update address, which is often called the **update URL** or **DynDNS**.

## Address {#address}

The server visits this address to report the change. It fills in three things:

- `{host}` becomes the domain name.
- `{ip}` becomes the new internet address.
- `{token}` becomes the token or password.

For example `https://dns.example.com/update?hostname={host}&myip={ip}&password={token}`.

## Domain names {#hosts}

One per line. The names must exist already at your provider.

## Token or password {#token}

You get it on the website of the provider. It is kept in a file that only the server can read, and never shown again. When you change the address or the provider, check that it belongs to the token: the token is sent there.
