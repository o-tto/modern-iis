# HTTP Headers

Headers are extra lines that browsers and servers send along with every request and answer. Visitors do not see them. Most websites need no changes here.

Enter one header per line, in the form `Name: value`. Leave the value empty to remove a header, for example `Server:`.

## Safe headers {#safe}

**Add safe headers** adds a few headers that protect visitors, but only to answers that do not have them. What the app sends itself always stays, and so does what you enter below. See [Security](security#headers) for what they do.

## Sent to visitors {#response}

Added to every answer of this website. When the app sends the same header, yours replaces it. Examples:

- `X-Frame-Options: SAMEORIGIN` prevents that other websites show yours inside their own page.
- `X-Content-Type-Options: nosniff` prevents that browsers guess the type of a file.
- `Strict-Transport-Security: max-age=86400` makes browsers only use https, here for a day. Be careful with this one: browsers remember it, so https must keep working.

## Sent to the app {#request}

Added to every request before the app or the other server gets it. A visitor cannot change a header that is set here. Example: `X-Environment: production`.

Headers about the connection and the visitor, such as `Host` and `X-Forwarded-For`, are set by the server itself and cannot be changed here.
