# Sites from GitHub

The server can get the source code of a website from GitHub, build it and run it. This needs some [programs](github#needs) on the server.

Only add repositories that you trust, because a build runs code from the repository.

## What is needed {#needs}

- **Git,** always.
- **The .NET SDK,** for .NET apps.
- **Node.js,** for front ends and Node.js apps. Some projects need a newer version than you have; the build log then names it.
- **Python,** for Python apps.

[Components](components#tools) installs the first three for you.

When you add a website, the server first looks into the repository. It tells you when it cannot read the repository, when the branch does not exist, and when a program is missing or too old. Some things only show during the build, such as a package that needs another version.

## Repository {#repository}

Enter `owner/name` for a repository on GitHub, as in its address `github.com/owner/name`. For another Git server, enter the full https address.

Do not put a password or token in the address. See [Private repositories](github#token).

## Branch {#branch}

The branch to build. Leave it empty for the default branch of the repository, usually `main`.

## Project file or folder {#project}

Leave it empty, and the server looks for it: the only ASP.NET Core project, or else a `package.json`, a Python app or an `index.html`.

When the repository holds more than one web project, enter the one you want, such as `src/Shop/Shop.csproj`. When the website is in a subfolder, enter that folder, such as `frontend`.

## Update a website {#update}

Choose **Update from Repository** in the Actions pane to get and build the newest version. Or let it happen [by itself](github#automatic).

- The website keeps running during the build. Visitors only wait for a moment while the new version starts.
- A version that does not build is not installed. When a new version does not start, the previous one is put back.
- Files that the app made itself, such as a database or uploads, stay. So do files that you changed on the server, such as `appsettings.json`.

## Update automatically {#automatic}

The server looks every 5 minutes for a new version in the branch, and installs it. Everybody who can change that branch then changes your website. A version that does not build or start is not used, and is not tried again until there is a newer one.

## Test version {#test}

**Add Test Version...** makes a second website from another branch, such as `develop`, at its own address. Try it there. When it is good, choose **Put Test Version in Use** on the page of the test version. The two websites then change branches and both are built again, so going back works in the same way. From then on, updates of the website come from the branch that was tested.

Each website keeps its own data. What you try in the test version is not seen by visitors, and the website keeps the data that it had.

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
- **This project needs a newer Node.js:** install the version that the text names.
- **Building needs the .NET SDK:** install it with [Components](components#tools).
