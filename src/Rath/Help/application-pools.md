# Application Pools

An application pool runs one website in its own process, with its own user. When a website crashes or uses too much, the others keep working. A website that only forwards to another server has no application pool.

## Status {#status}

- **Started:** the app runs and visitors are sent to it.
- **Starting:** the app is being started. Visitors wait for it, for at most 30 seconds.
- **Sleeping:** nobody visited for a while, so the app was stopped to save memory. The next visitor starts it. See [Sleep](application-pools#sleep).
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

## Hide values {#hidden}

Names of variables that hold a password or key. The window then shows dots instead of the value, so that somebody who looks at your screen does not see it. To change the value, replace the dots.

The settings file of the server still holds the value, because the app needs it. Only administrators can open that file.

## Start command {#command}

Only for Node.js and Python apps. What has to be started, when the server does not find it itself. Leave out the word `node` or `python`:

    dist/server.js
    -m uvicorn main:app --port {port}

The server replaces `{port}` by the port that the app must use. That number is also in the environment variable `PORT`.

## Run as another user {#user}

Every app has [its own user](security#users), which is the safest choice. Only change this when an app really needs the rights of another one.

- **Windows:** `NetworkService` or `LocalService`. The first one can sign in to other computers in a domain as this computer.
- **Linux:** a user that exists on this computer, but never root.

Apps with the same user can open each other's files. An app from a repository cannot use this.

## Rapid-fail protection {#rapid-fail}

An app that crashes is started again: at once the first time, and then with more time in between. **Maximum failures** within the **failure interval** stops that, so that a broken app does not keep the computer busy. Normally that is 5 failures in 5 minutes.

## Startup time limit {#startup}

How many seconds the app gets to become ready. An app that takes longer counts as failed. Give more time to an app that has a lot to do first, such as updating a large database. Normally 120 seconds.

## Shutdown time limit {#shutdown}

How many seconds the app gets to finish its work when it is stopped or recycled. After that, it is ended. Give more time to an app that handles long downloads or uploads. Normally 30 seconds.

## Worker processes {#processes}

A worker process is the running app of an application pool. The list shows its **Process Name** and **Process ID**, which are also in Task Manager, the memory of the app and everything it started, and its **Identity**: the user that it runs as. See [Security](security#users).

The process has the name of the pool: the pool `Shop` runs as `ModernIIS.Shop`. See [Processes and module names](modules#sites) for the exceptions.

## Automatic recycling {#recycling}

**Recycling** on the page of a website lets the server look after the app. Everything is off when you add a website.

## Memory limit {#memory}

When the app uses more memory than this, it is recycled. Look at **Performance** for a few days first, and choose about twice what is normal. Only the app itself counts, and not the [programs that it starts](monitoring#programs). When an app needs more than the limit right after its start, it is not recycled, and the event log says so.

## Every day at {#time}

Recycles the app every day at this time, such as 03:00. This helps with an app that becomes slow after some days.

## Sleep {#sleep}

Stops an app when nobody visited it for this number of minutes, to save memory. The next visitor starts it again, and waits some seconds. Useful for websites that are not used much. Do not use it for an app that does work of its own in the background.

## Health check {#health}

An app can run and still not work. The server asks this address of the app every 30 seconds. After three times without a good answer within 10 seconds, the app is recycled. A status of 400 or higher is not good.

Use an address that answers quickly, such as `/health`. When it also fails while a database is down, recycling does not help.
