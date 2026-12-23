# Redirects

Sends visitors to another address. Use it after you renamed a page, or to give a website one name when it has several.

## Path {#path}

The address that is no longer used, such as `/old`. The redirect also counts for everything below it, such as `/old/page`. Leave it empty to send the visitors of the whole website somewhere else.

## Host name {#host}

Only sends visitors who used this name. For example, to make everybody use the name with `www`:

1. Give the website a [binding](bindings) for `example.com` and one for `www.example.com`.
2. Add a redirect with host name `example.com` and no path, to `https://www.example.com`.

## Send visitors to {#to}

A full address such as `https://www.example.com/shop`, or a path on the same website such as `/new`.

## Keep the rest of the address {#rest}

- **On:** `/old/page?id=3` goes to `/new/page?id=3`. Use this when all pages moved together.
- **Off:** everything goes to exactly the address that you entered.

## Permanent {#permanent}

A browser remembers a permanent redirect, and search engines replace the old address by the new one. That is what you want after a real move. But when you change your mind, visitors who were there before still go to the old target. Leave it off until you are sure.

To send visitors from http to https, use [the option in Basic Settings](websites#redirect) instead.
