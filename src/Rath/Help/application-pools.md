# Application Pools

An application pool runs one website in its own process, with its own user. When a website crashes or uses too much, the others keep working. A website that only forwards to another server has no application pool.

## Status {#status}

- **Started:** the app runs and visitors are sent to it.
- **Starting:** the app is being started. Visitors wait for it, for at most 30 seconds.
- **Stopped:** somebody stopped it. Visitors get "Service Unavailable".
- **Failed:** it crashed too often, so the server stopped trying. The page of the website shows the reason. Solve that, and choose **Start**.

**Recent failures** counts the crashes within the failure interval.

## Recycle {#recycle}

Starts a new process, sends new visitors to it, and stops the old process when it has finished its work. Visitors do not notice it. Use it when an app has become slow, or after you changed its settings file.

When the new process does not start, the old one simply stays.

## Environment variables {#variables}

Settings that the app reads when it starts, one per line, in the form `NAME=value`. The app is recycled when you change them. For example:

    ASPNETCORE_ENVIRONMENT=Development
    ConnectionStrings__Default=Data Source=shop.db

In .NET, two underscores stand for a level in `appsettings.json`: the second example sets `Default` inside `ConnectionStrings`. When the `web.config` of the app sets the same variable, the one here is used. The server chooses the port of the app itself, so `ASPNETCORE_URLS` cannot be changed.

## Rapid-fail protection {#rapid-fail}

An app that crashes is started again: at once the first time, and then with more time in between. **Maximum failures** within the **failure interval** stops that, so that a broken app does not keep the computer busy. Normally that is 5 failures in 5 minutes.

## Startup time limit {#startup}

How many seconds the app gets to become ready. An app that takes longer counts as failed. Give more time to an app that has a lot to do first, such as updating a large database. Normally 120 seconds.

## Shutdown time limit {#shutdown}

How many seconds the app gets to finish its work when it is stopped or recycled. After that, it is ended. Give more time to an app that handles long downloads or uploads. Normally 30 seconds.

## Worker processes {#processes}

A worker process is the running app of an application pool. The list shows its **Process ID**, which is also in Task Manager, its memory now, and its **Identity**: the user that it runs as. See [Security](security#users).
