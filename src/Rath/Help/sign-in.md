# Sign-in

Lets only the people that you choose open a website. The server asks for the name and password before the visitor reaches the website, so this works for every kind of website. The website itself does not have to do anything.

When there are no users and no accounts, everybody can open the website.

## Users {#users}

Everybody in this list can sign in with a name and a password. A password has at least 8 characters. Only a code that is made from it is kept, so nobody can look a password up. When somebody forgets it, set a new one here.

After ten wrong passwords, an address has to wait 10 minutes. A visitor stays signed in for a week. Programs can send the name and password with each request, which is called Basic authentication.

## Accounts of Google, Microsoft and GitHub {#accounts}

Visitors can also sign in with an account that they already have. First register this server with the provider: see [Sign-in providers](sign-in#providers). Then turn the provider on here, and enter who may come in.

## People {#people}

One per line:

- **An e-mail address,** such as `jan@example.com`.
- **Everybody of an organisation:** `*@example.com`.
- **A user name of GitHub,** such as `octocat`.

Nobody else can come in, also not with a valid account.

## Paths that stay open {#open}

Addresses that everybody can open without signing in, with everything below them. Use it for an address that another program visits, such as `/health` or `/api/webhook`.

## Use https {#https}

With http, a password can be read by others on the way. Use an https [binding](bindings) for a website with a sign-in, and [redirect http visitors](websites#redirect) to it.

## Sign-in providers {#providers}

Set these up once for the whole server, with **Sign-in Providers...** on the page of the server. At the website of the provider, register a new web application. You get a **client ID** and a **client secret** to copy here.

- **Google:** in Google Cloud, under **Credentials**, make an **OAuth client ID** for a web application.
- **Microsoft:** in Microsoft Entra, under **App registrations**, make a new registration and then a client secret.
- **GitHub:** in the settings of your account, under **Developer settings**, make a new **OAuth App**.

The provider asks for a redirect address, which is also called a callback address. It is the address of your website, followed by one of these:

    /.modern-iis/callback/google
    /.modern-iis/callback/microsoft
    /.modern-iis/callback/github

For example `https://shop.example.com/.modern-iis/callback/google`. Google and Microsoft accept several addresses, one for each website. GitHub accepts one for each OAuth App.

## Microsoft tenant ID {#tenant}

Decides whose accounts are accepted: the ID of your organisation, which is on the overview page of Microsoft Entra, or `consumers` for personal accounts such as those of Outlook.com.
