# Connections

One manager can manage several servers. Each has its own place in the **Connections** pane on the left, with its application pools and sites. This is useful for a server without a screen, such as one in a data center.

The other server must run Linux, and you must be able to sign in there with SSH. The computer with the manager can run Windows or Linux.

## Connect to a server {#connect}

1. Choose **Connect to a Server...** in the **File** menu, or in the Actions pane of a server.
2. Enter the address and the user name, and choose **Connect**.
3. The first time, the manager shows the key of the server. Check it when the connection goes over the internet, because it proves that this is really your server.
4. Enter the password, when you have no key.

When Modern IIS is not on that server yet, choose **Install Modern IIS...** in the Actions pane. The manager gets the right file, sends it over the connection and installs it. A web server that is already there keeps its ports, so give your first websites other ports until you stop it.

## Server and port {#server}

The name or address of the server, as you use it with `ssh`. The port is nearly always 22.

Names from your SSH settings file work as well, including a server that you reach through another one.

## User name {#user}

Root can do everything. Another user works too, when that user may use `sudo` on the server. To install, update, start and stop Modern IIS, `sudo` must not ask for a password.

## Name {#name}

What the **Connections** pane shows. It changes nothing on the server.

## Password or key {#password}

The manager uses the SSH program of your system. A key that works with `ssh` works here too, and then you are asked nothing.

With a password, or a key that has one, the manager asks for it once. It remembers it until you close the manager, and never saves it. After you open the manager again, choose **Connect** at that server.

After a refusal the manager does not try again by itself, because some servers block an address after a few wrong passwords.

## Updates {#update}

The manager and the server must have the same version. After you updated the manager, choose **Update to...** at each other server. Its websites stay as they are, and are offline for a moment.

## What is different on another server {#differences}

- You type the path of a folder, because the manager cannot look in the folders there.
- You cannot drop files on the window or update from a zip file. Copy the files yourself, for example with `scp`, or build the website [from GitHub](github).
- **Browse** opens the address of that server, and not localhost.
- **Components** is only about this computer.

## Is this safe? {#safe}

Nothing extra is opened on the network. Everything goes through SSH, and a small program at the other end passes it on to Modern IIS inside that server. Who may not manage Modern IIS there, cannot do it from here either.

## The connection does not work {#problems}

- **Not reachable**: check the address, and whether `ssh` works in a terminal on this computer.
- **Another key than before**: normal after the server was installed again. If it was not, find out why first.
- **Signing in is refused**: many servers do not let root in with a password. Use a key, or another user.
