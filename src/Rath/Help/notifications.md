# Notifications

Tells you when something is wrong: an app that crashes or fails its health check, a build or task that fails, or a certificate that cannot be renewed. Problems of the same part within 10 minutes come together in one message.

Choose **Send Test** to save the settings and see whether a message arrives.

## E-mail {#mail}

The server sends the message through the mail server of your e-mail provider. The provider calls that the SMTP server, and explains the settings on its website.

- **Port:** usually 587. The connection is encrypted, except on port 25. Port 465 does not work here.
- **User name:** usually your e-mail address.
- **Password:** many providers want an **app password**, which is a special password for one program. You make it in the settings of your account.

The password is kept in a file that only the server can read. It is never shown again.

## Phone {#phone}

With the free app **ntfy**, a message arrives on your phone at once:

1. Install ntfy on your phone.
2. Choose **Subscribe to topic**, and enter a name that nobody can guess, such as `server-k3v9x2m7`.
3. Enter here `https://ntfy.sh/` followed by that name.

Everybody who knows the name can read the messages, and they go through the server of ntfy. The server sends the text to the address with POST, so another service that accepts that works too.
