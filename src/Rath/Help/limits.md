# Limits

Protects a website, and the other websites on the server, against too much work. All limits are off when you add a website. A limit of 0 means no limit.

## Largest upload {#upload}

The largest file or form that a visitor can send, in megabytes. Bigger ones get "Content Too Large". The app itself can have a lower limit of its own; a .NET app normally accepts 30 MB.

## Requests per minute {#requests}

How much one visitor can ask in a minute. A visitor who asks more gets "Too Many Requests" until the minute is over.

One page is many requests, because every picture and script counts. Choose at least 300 for a website that people visit. For an API, a lower number can be right. Everybody in one office or house often has the same address, and counts as one visitor.

## Requests at the same moment {#connections}

How many requests of all visitors together are handled at once. The rest gets "Service Unavailable". Use it for an app that becomes slow or crashes when it is busy.

## Speed {#speed}

How many kilobytes per second this website sends, for all visitors together. Use it for a website with large downloads on a connection that you also use for something else. A connection of 100 Mbit/s can send about 12000 KB per second.

## Shut out attackers {#attackers}

Programs on the internet try every server for known holes. They ask for addresses such as `/.env` and `/wp-login.php`, or guess passwords. With this option, an address that does so a few times gets nothing from this website for an hour. The event log says who was shut out.

It is safe to turn this on for nearly every website. The exception is a website that has such addresses itself, such as WordPress behind a [reverse proxy](reverse-proxy). This computer itself is never shut out.
