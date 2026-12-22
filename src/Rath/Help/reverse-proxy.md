# Reverse Proxy

A reverse proxy website has no files of its own. It passes every visitor to another web server and sends back the answer. Use it for something that already runs, such as a Node.js app or a server elsewhere in your network, and let this server take care of https and host names.

## Address of the server {#server}

The address where the other server can be reached from this computer, with http or https and without a path: `http://localhost:3000` or `http://10.8.0.2:8080`.

## Extra authority {#authority}

Only needed when the other server uses https with a local certificate, which this server does not trust by itself. On a server with Modern IIS, choose **Server Certificates**, **Export Local Authority...**, and choose that file here.

## Several servers {#servers}

Enter one address per line when several servers have the same content. A server that does not answer is skipped, and the visitor gets the answer of the next one. Something that a visitor sends, such as an order form, is not sent a second time, because it could have arrived already.

## Choose between servers {#balancing}

- **Take turns (round robin):** every server gets as many visitors. A good choice when they are equally fast.
- **The least busy server:** the server with the fewest open requests. Better when some requests take much longer than others.
- **The first one that works (failover):** everybody goes to the first server. The others are spare and only used when the ones before them are down.

## Keep a visitor on the same server {#sticky}

Some apps remember a visitor in their own memory, such as a shopping basket or a login. When the next request goes to another server, that is gone. This option remembers with a cookie which server a visitor had. Leave it off when the app does not need it, because the work is then divided better.

## Health check {#health}

A path, such as `/health`, that this server asks of every server each 10 seconds. A server that does not answer, or answers with an error, gets no visitors until it is well again.

Leave it empty when the servers have no such page. A server that is down is then noticed by the first visitor, and tried again after 10 seconds.

## Time limit {#timeout}

How many seconds the other server may be silent before the visitor gets "Gateway Timeout". Normally 120. Choose more for reports or exports that take long. The highest is 86400, which is a day.

## Name of the server {#name}

Normally the other server sees the name that the visitor typed, such as `shop.example.com`. That is right for most apps. Turn this option on when the other server only answers to its own name, as many services on the internet do.

## What the other server knows about the visitor {#visitor}

The other server sees this server as its visitor. The real address, https and host name are in the headers `X-Forwarded-For`, `X-Forwarded-Proto` and `X-Forwarded-Host`. When the other server runs Modern IIS too, add this server to its [Trusted Proxies](trusted-proxies).
