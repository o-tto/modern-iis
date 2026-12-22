# Monitoring

## Requests and response time {#charts}

The charts on the page of the server count all websites together; those on the page of a website count only that one. Choose the period with **Show**, and point at a line to read a value.

- **Requests:** how often something was asked. One page can be many requests, because every picture and script counts.
- **Average Response Time:** how long it took until the answer was complete. Lower is better. A gap means that there were no visitors.

Connections that stay open on purpose, such as WebSockets, do not count in the response time.

## Event log {#events}

Shows what the server did: websites that started, stopped or crashed, certificates that were renewed, and builds. Double-click an event to read all of it. The page of a website only shows the events of that website.

The **Source** says which part it is about:

- **Hank:** the process of a website. Its application pool is in brackets.
- **Runkle:** the proxy, which receives all visitors.
- **Abby:** certificates.
- **Ashby:** builds from a repository.
- **Karen:** the server itself.

This list begins when the server starts, and holds the last 500 events. The files in the folder `logs` hold the events of the last 14 days on which something happened. See [Where are my files?](components#files).

## Console output {#output}

Everything that the app writes to its console. The **Stream** is **Error** for messages that the app marked as errors. For an app that does not start, the reason is usually here. The last 1000 lines are kept until the server stops.
