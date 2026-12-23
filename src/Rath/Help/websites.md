# Websites

A website is a name, some content and one or more [bindings](bindings). The content is a folder on this computer, a repository on GitHub, or another web server.

## What can I host? {#content}

- **Plain HTML:** choose the folder that holds `index.html`.
- **Vue, React, Angular or Svelte:** run `npm run build` first and choose the folder with the result, usually `dist`.
- **ASP.NET Core (Razor, MVC, Blazor or an API):** run `dotnet publish` first and choose the publish folder. The folder with the source code does not work. The .NET runtime that the app was made for must be on this computer, unless the app was published as self-contained.
- **Source code of any of these on GitHub:** choose **GitHub repository**, and the server builds it for you. See [Sites from GitHub](github).
- **A Node.js or Python app:** choose its folder. See [Node.js and Python](websites#scripts).
- **Something that already runs on its own port:** choose **Another web server (reverse proxy)**. See [Reverse Proxy](reverse-proxy).

Apps for the old .NET Framework and PHP cannot run here. You can leave them on another web server and forward to that one.

A front end and an API can share one website: add the front end as the website, and send `/api` to the API with a [path rule](path-rules).

## Site name {#name}

The name of the website in this manager. Visitors do not see it. It can have at most 64 characters, and must be different from the names of the other websites.

## Application pool {#pool}

Every website with a folder or repository gets its own [application pool](application-pools), with the same name. You cannot choose it. When you rename the website later, the application pool keeps its first name.

## Physical path {#path}

The full path of the folder that holds the website, such as `C:\Sites\shop` or `/srv/shop`.

When Modern IIS is installed, every website runs as its own user, and that user cannot open your files. That is why the manager asks to give it access to this folder. An app may then write in its folder; static files can only be read. See [Security](security#folders).

## Content type {#type}

- **Detect automatically:** a folder with a published .NET app becomes a .NET app, and a folder with only an `index.html` becomes static files. This is nearly always right.
- **.NET app:** the server starts the app and sends visitors to it.
- **Node.js app** and **Python app:** the server starts the app with Node.js or Python. See [below](websites#scripts).
- **Static files:** the server sends the files as they are. Files that begin with a dot, `appsettings` files and files that end with `.config` are never sent.

## Node.js and Python {#scripts}

The server starts the app, restarts it after a crash, and sends visitors to it. Node.js or Python must be installed on this computer for all users.

- **Node.js:** the server uses the `start` script of `package.json` when that is a simple `node` command, or else `server.js`, `index.js` or `app.js`. Run `npm install` in the folder first.
- **Python:** the server starts `app.py`, `main.py` or `server.py`. When the folder has a virtual environment in `.venv` or `venv`, that is used.

The app must listen on the port in the environment variable `PORT`. For something else, enter a [start command](application-pools#command).

## Single-page app {#spa}

Vue, React and Angular often make their own addresses, such as `/products/12`, for which no file exists. Without this option, a visitor who opens or refreshes such an address gets "Not Found". With it, the server answers with `index.html`, and the front end shows the right page.

Leave it off for ordinary HTML pages, because visitors then never see that an address is wrong.

## Redirect http visitors to https {#redirect}

Sends everybody who uses an http address to the same page on https. The website needs an https [binding](bindings) first. Without one, you cannot turn this option on.

## Status {#status}

The top of the page shows what the website does now. After you choose **Start**, you can follow it there: first **Starting**, with the last messages of the app, and then **Started** or **Failed**.

- **The process** has the [name](modules#sites) and number that you also see in Task Manager, and shows how long it runs and how much memory it uses.
- **The start page** is asked once for each new process. You see the title of the page, the status and how long it took. Status 200 is good. This does not count as a visitor, but the app may write it in its own log.
- **The black box** appears while the app starts, or when it failed. It shows the last lines of [Console Output](monitoring#output).

## Start, stop and restart {#start}

- **Start Website immediately:** turn this off when you want to finish the settings first. You start the website later with **Start** in the Actions pane.
- **Stop:** visitors get "Not Found", and the website stays stopped when the computer starts again.
- **Restart:** starts a new process, and only then stops the old one. Visitors do not notice it.
- **Remove:** removes the website from the server. Its files stay where they are.

## Drop a folder or zip file {#drop}

You can drop a folder or zip file with a website on the window of the manager.

- **On the page of a website:** its files are replaced. The app is stopped for a moment. Files that are only in the website stay, such as a database, but a file with the same name is replaced and cannot be put back.
- **Anywhere else:** a new website is added.

**Update from Zip File...** in the Actions pane does the same. A website from GitHub gets its files from the repository, so this is not for those.

## Copy a website {#copy}

**Copy Website...** makes a second website with the same settings, at its own address. The files are copied when the new folder is empty. A database in the folder is copied too; the two are separate from then on.

## Share for an hour {#share}

Gives a website a temporary address on the internet, for example to show it to somebody. You do not have to open the firewall or router.

- The address is copied, and is also under the title of the website. After an hour it stops working. **Stop Sharing** does that earlier.
- The traffic goes through the free service `localhost.run`, which can read it. Do not use it for private data.
- Everybody who knows the address can open the website. A [sign-in](sign-in) still counts, and so do [IP address restrictions](ip-restrictions).
- It needs the OpenSSH client, which is part of Windows, Linux Mint and Fedora.

## QR code {#qr}

Shows a picture with the address of the website. Point the camera of a phone at it to open the website. A website without a host name gets the address of this computer in your network, so the phone must be on the same network.
