# Monitoring

## All websites at once {#overview}

The page of the server shows every website in one table. **Requests**, **Typical**, **Average** and **Failed** are about the period that you choose with **Show**. **CPU** and **Memory** are what its app uses now, with the [programs that it started](monitoring#programs); a reverse proxy has no process of its own. Double-click a website to open it.

- Red: the website has failed, or visitors cannot reach it.
- Yellow: some requests failed (status 500 or higher), or the maintenance page is on.

Next to **Show** is how busy and full the computer is. The text turns red when the memory or the disk is almost full. **Proxy** is the memory of the part that receives all visitors.

## How visitors reach a website {#diagram}

The page of a website shows the way of a request: the addresses that visitors use, what the server checks, and the app, files or other server that gives the answer. A ✓ is switched on, and a – is not. Above the arrows are the number of requests, and the [typical response time](monitoring#charts) or the [path](path-rules).

A green arrow works. A grey one is stopped, and a red one leads to something that does not answer.

## Requests and response time {#charts}

The charts on the page of the server count all websites together; those on the page of a website count only that one. Choose the period with **Show**, and point at a line to read a value.

- **Requests:** how often something was asked. One page can be many requests, because every picture and script counts.
- **Typical Response Time:** half of the requests got their complete answer faster than this. Lower is better. A gap means that there were no visitors.

The average is next to it. When that is much higher, most visitors are served quickly and a few requests are very slow: look at the [slowest pages](monitoring#slowest). Moments from before version 0.6.1 only have an average, so the line shows that for them.

Connections that stay open on purpose, such as WebSockets and the live images of a camera, do not count in the response time.

## Event log {#events}

Shows what the server did: websites that started, stopped or crashed, certificates that were renewed, and builds. Double-click an event to read all of it. The page of a website only shows the events of that website.

The **Source** says which part it is about. [Processes and module names](modules) tells more about them.

- **Hank:** the process of a website. Its application pool is in brackets.
- **Runkle:** the proxy, which receives all visitors.
- **Abby:** certificates.
- **Ashby:** builds from a repository.
- **Becca:** a change of the settings.
- **Karen:** the server itself.
- **Task:** a [scheduled task](tasks).

This list begins when the server starts, and holds the last 500 events. The files in the folder `logs` hold the events of the last 14 days on which something happened. See [Where are my files?](components#files).

## Console output {#output}

Everything that the app writes to its console. The **Stream** is **Error** for messages that the app marked as errors. For an app that does not start, the reason is usually here. The last 1000 lines are kept until the server stops.

## Requests {#requests}

The last 500 requests of a website, as they come in. Double-click one to read everything about it.

- **Red:** it failed, with a status of 500 or higher. Look at the errors of the app.
- **Yellow:** it was refused or not found, with a status between 400 and 499.
- **Blue:** it took more than a second. A connection that stays open on purpose does not turn blue.

All requests are also in files, one per day, in the folder `logs/requests` of the server. They are in the format of IIS, so programs that read those logs can use them. They are kept for 30 days. The part of an address after the question mark is left out, because it can hold private things. The files hold the addresses of visitors, which are personal data.

## Slowest pages {#slowest}

Which addresses take the most time, since the server started. Numbers in an address count as one page: `/orders/12` and `/orders/13` are together `/orders/{id}`. **Errors** counts the answers with status 500 or higher. Addresses with a connection that stays open on purpose are left out.

## Errors {#errors}

The errors that the app wrote to its console. The same error is shown once, with how often it happened, so that you see what matters most. Double-click one to read all of it. The list begins when the server starts.

## Performance {#load}

How much of the processor and memory an app uses, during the last hour. 100% is the whole processor of this computer. Memory that keeps rising for days can be a leak: set a [memory limit](application-pools#memory).

## Programs that an app starts {#programs}

Some apps start other programs, such as `ffprobe` for videos. Their processor and memory count with the app, in the charts and in the table of the server. The top of the page of the website shows which ones run now, how many, and what they use.

- Processor time also counts for a program that starts and stops between two measurements. Its memory is only seen when it runs at the moment of a measurement.
- Of these programs, only the memory that is their own counts. What they share with others would otherwise count more than once.
- On Linux, a program that makes itself fully independent of the app (a daemon) does not count.
