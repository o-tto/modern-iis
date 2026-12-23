# Path Rules

A path rule lets another website or server answer a part of a website. The rest of the website works as before. Use it to give a front end and its API one address, for example `/api` to `http://localhost:3000`. Visitors only see the website.

## Path {#path}

The first part of the address after the host name, such as `/api`. The rule also counts for everything below it: `/api/users` belongs to it, but `/apis` does not.

When several rules fit, the longest one is used: `/api/orders` goes before `/api`.

## Another website on this server {#website}

You can put several apps under one address: add each app as a website first, and then choose it here. The app keeps its own process, user and settings.

For visitors who come in this way, the sign-in, limits, headers and restrictions of the website with the rule count, and not those of the other one. When the other website has a binding of its own, it can still be visited there too. Give that binding the address `127.0.0.1` to keep it inside this computer.

## Server {#server}

The address of the server that answers, with http or https and without a path: `http://localhost:3000`. An https server needs a certificate that is trusted everywhere, not a local one.

## Remove the path {#remove}

- **Off:** the server gets the whole address. `/api/users` arrives as `/api/users`.
- **On:** the path of the rule is taken off. `/api/users` arrives as `/users`.

Look at the addresses that the other app knows itself. When its own addresses begin with `/api`, leave this off. When everything on the server gives "Not Found", this option is usually the reason.
