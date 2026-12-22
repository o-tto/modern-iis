# Websites

A website is a name, some content and one or more [bindings](bindings). The content is a folder on this computer, a repository on GitHub, or another web server.

## What can I host? {#content}

- **Plain HTML:** choose the folder that holds `index.html`.
- **Vue, React, Angular or Svelte:** run `npm run build` first and choose the folder with the result, usually `dist`.
- **ASP.NET Core (Razor, MVC, Blazor or an API):** run `dotnet publish` first and choose the publish folder. The folder with the source code does not work. The .NET runtime that the app was made for must be on this computer, unless the app was published as self-contained.
- **Source code of any of these on GitHub:** choose **GitHub repository**, and the server builds it for you. See [Sites from GitHub](github).
- **Something that already runs, such as Node.js:** choose **Another web server (reverse proxy)**. See [Reverse Proxy](reverse-proxy).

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
- **Static files:** the server sends the files as they are. Files that begin with a dot, `appsettings` files and files that end with `.config` are never sent.

## Single-page app {#spa}

Vue, React and Angular often make their own addresses, such as `/products/12`, for which no file exists. Without this option, a visitor who opens or refreshes such an address gets "Not Found". With it, the server answers with `index.html`, and the front end shows the right page.

Leave it off for ordinary HTML pages, because visitors then never see that an address is wrong.

## Redirect http visitors to https {#redirect}

Sends everybody who uses an http address to the same page on https. The website needs an https [binding](bindings) first. Without one, you cannot turn this option on.

## Start, stop and restart {#start}

- **Start Website immediately:** turn this off when you want to finish the settings first. You start the website later with **Start** in the Actions pane.
- **Stop:** visitors get "Not Found", and the website stays stopped when the computer starts again.
- **Restart:** starts a new process, and only then stops the old one. Visitors do not notice it.
- **Remove:** removes the website from the server. Its files stay where they are.
