# IP Address Restrictions

Lets only certain computers visit a website, for example those in your own network. Everybody else gets "Forbidden".

## Everybody or only the home network {#home}

You choose this when you add a website, and can change it here later. **Only my home network** lets in computers with an address that only exists inside a home or office, such as `192.168.1.20` or `10.0.0.5`, and computers on the same IPv6 network as the server.

Visitors who come through another server are refused, also when that server is one of the [trusted proxies](trusted-proxies). So a website for at home cannot show up on the internet by accident. It cannot be [shared for an hour](websites#share) either.

- **Open the Firewall** opens the port only for the home network, as long as no other website opened it for everybody.
- A VPN into your home counts as home, because its addresses do too.
- Some routers replace the address of visitors from the internet by their own. Do not forward the port of such a website in the router.
- On a server in a data center, the computers of others can be in the same network. Use **Addresses** below there.

## Addresses {#addresses}

Enter one address or range per line. Leave it empty to let everybody in.

- **One computer:** `192.168.1.20`
- **A home network:** `192.168.1.0/24` covers 192.168.1.0 up to 192.168.1.255
- **This computer itself:** `127.0.0.1` and `::1`, on two lines

A computer can also have an IPv6 address, such as `2001:db8::20`. When a computer that should have access is refused, that is often the reason: add its IPv6 address or range too.

When another server forwards visitors to this one, add that server to [Trusted Proxies](trusted-proxies). Otherwise everybody seems to come from its address.

This is not a replacement for a [sign-in](sign-in). Everybody in an allowed network can open the website.

## Refused addresses {#blocked}

These can never visit the website, also when they are in the list of allowed addresses. Use it for somebody who causes trouble. An attacker often has many addresses, so [Shut out attackers](limits#attackers) works better against those.
