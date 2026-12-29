# Watch Addresses

Visits addresses every minute, and tells you when one no longer answers.

A server that loses its connection cannot tell you that itself: for the server, everything still looks fine. So let another server look. With Modern IIS on two servers, let each of them watch the other.

Turn on [Notifications](notifications) too. Without them, a problem is only in the event log.

## Which addresses {#addresses}

One per line, with `http://` or `https://`, such as `https://www.example.com` or `http://10.8.0.2:8080/health`.

- After three wrong answers in a row you get a message, and another one when the address answers again.
- **Wrong** is no answer within 10 seconds, a status of 500 or higher, or a certificate that is not right. A page that does not exist, or that asks for a password, still shows that the server works.
- The visits count as requests of the website, because they come in like those of every visitor.

An address on the same server only shows whether the website works there, not whether others can reach it.
