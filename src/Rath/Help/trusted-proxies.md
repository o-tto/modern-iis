# Trusted Proxies

Only needed when another server, such as a reverse proxy or a load balancer, receives the visitors and forwards them to this server. When visitors reach this server directly, leave it empty.

## Addresses {#addresses}

The address that the other server uses to reach this one, or a range, one per line: `10.8.0.1` or `10.8.0.0/24`.

The other server tells in headers who the visitor is and whether they use https. This server only believes that from the addresses in this list, because anybody can send such headers. Without the address here, the app and the [IP address restrictions](ip-restrictions) see the other server as the visitor.

A website that is [only for the home network](ip-restrictions#home) refuses the visitors that these servers pass on.

Do not add addresses that you do not control.

## Example: a server at home behind a server on the internet {#example}

Say the server `datacenter` receives the visitors and has address 10.8.0.1, and the app runs on the server `home` with address 10.8.0.2.

1. Connect both with a VPN such as WireGuard, so that nothing at home is open to the internet.
2. On `home`, add the website with http, port 8080 and host name `shop.example.com`. Add 10.8.0.1 to **Trusted Proxies...** in the Actions pane of the server.
3. On `datacenter`, add a website with **Another web server (reverse proxy)**, the address `http://10.8.0.2:8080`, and an https binding for `shop.example.com`.

You can manage both servers in one window: see [Connections](connections).
