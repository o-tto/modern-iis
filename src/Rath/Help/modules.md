# Processes and module names

Modern IIS is not one program but a few small ones, so that a problem in one does not stop the others. Each part has a first name. You see these names in the **Event Log**, in Task Manager or `top`, and in the installation folder. You never have to start or stop them yourself.

## Programs that always run {#always}

- **Karen** (`ModernIIS.Karen`) is the server itself, the supervisor. She starts all other parts, watches them and starts them again when they stop. The manager talks to her. In the services of your system she is called **Modern IIS**.
- **Runkle** (`ModernIIS.Runkle`) is the proxy: the front door. All visitors come in through him, and he sends each request to the right website. He also handles https, redirects, sign-in and limits.

## Your websites {#sites}

Every website has its own process, with the name of its application pool: the pool `Shop` runs as `ModernIIS.Shop`. **Worker Processes** shows the name and process ID of each.

On Windows you see a second, small one next to it: `ModernIIS.Shop.Host`. It starts and stops the app, and ends everything that the app leaves behind. Do not end it in Task Manager, because the app then stops too.

Some websites keep the name of the program that runs them, such as `dotnet`, `node` or `python`:

- **Node.js and Python apps on Windows.** Their `.Host` process does have the name of the website.
- **Apps that bring their own .NET** (self-contained) on Windows. These have the name of the app.
- **.NET apps on another disk than Modern IIS** on Windows, such as `D:`.

Some lists on Linux only show the first 15 letters of a name.

## Parts that help {#helpers}

- **Hank** (`ModernIIS.Hank`) starts the process of a website, with the user and the rights that belong to it. In the event log, **Hank (Shop)** is about the process of the application pool `Shop`. On Windows, Hank is also the `.Host` process.
- **Atticus** sends the files of a [static website](static-files). A website with only HTML, pictures and scripts is run by him, under the name of its application pool.
- **Ashby** (`ModernIIS.Ashby`) builds [websites from GitHub](github). He only runs during a build.
- **Abby** looks after the [certificates](certificates). She is a part of Karen, not a program of her own.
- **Becca** keeps the settings: she checks every change and saves it in the [settings file](components#files). She is a part of the other programs.
- **Rath** (`ModernIIS`) is this window, the manager. You can close it; the websites keep running.

## What happens when one stops {#crash}

- **The process of a website:** only that website is away for a moment. Karen starts it again. See [Rapid-fail protection](application-pools#rapid-fail).
- **Runkle:** visitors have to wait a second or so. The apps keep running.
- **Karen:** all websites stop with her, and the system starts her again within seconds.
- **Rath:** nothing. Open the manager again.
