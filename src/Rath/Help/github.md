# Sites from GitHub

The server can get the source code of a website from GitHub, build it and run it. This needs Git, and also the .NET SDK for .NET apps or Node.js for front ends. [Components](components#tools) installs them for you.

Only add repositories that you trust, because a build runs code from the repository.

## Repository {#repository}

Enter `owner/name` for a repository on GitHub, as in its address `github.com/owner/name`. For another Git server, enter the full https address.

Do not put a password or token in the address. See [Private repositories](github#token).

## Branch {#branch}

The branch to build. Leave it empty for the default branch of the repository, usually `main`.

## Project file or folder {#project}

Leave it empty, and the server looks for it: the only ASP.NET Core project, or else a `package.json` with a build script, or else an `index.html`.

When the repository holds more than one web project, enter the one you want, such as `src/Shop/Shop.csproj`. When the website is in a subfolder, enter that folder, such as `frontend`.

## Update a website {#update}

Choose **Update from Repository** in the Actions pane to get and build the newest version. This never happens by itself.

- The website keeps running during the build. Visitors only wait for a moment while the new version starts.
- A version that does not build is not installed. When a new version does not start, the previous one is put back.
- Files that the app made itself, such as a database or uploads, stay. So do files that you changed on the server, such as `appsettings.json`.

## Go back to an earlier version {#versions}

**Deployments** shows every version. Select one and choose **Go Back to This Version**. The server keeps the last five versions that worked; older ones stay in the list, but cannot be put back.

This does not undo changes to data, such as those in a database.

## Private repositories {#token}

Public repositories work without a token. For a private one, choose **GitHub Access...** in the Actions pane of the server:

1. Choose **Create a token on GitHub**, and sign in there.
2. Under **Repository access**, choose only the repositories that this server needs.
3. Under **Repository permissions**, set **Contents** to **Read-only**. Nothing else is needed.
4. Copy the token to this server.

The token is kept in a file that only the server can read. Websites and builds do not get it. A token stops working on its end date; then make a new one.

## When a build fails {#problems}

Choose **View Last Build Log** in the Actions pane. The reason is near the end. Common ones:

- **The repository does not exist, or it is private:** check the name, and set a token for a private repository.
- **The repository holds several web projects:** enter the right one in **Deployment Settings...**.
- **Building needs the .NET SDK:** install it with [Components](components#tools).
