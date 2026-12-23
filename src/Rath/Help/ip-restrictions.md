# IP Address Restrictions

Lets only certain computers visit a website, for example those in your own network. Everybody else gets "Forbidden".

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
