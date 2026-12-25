# Getting Started

Modern IIS runs your websites on this computer and makes them reachable for visitors. It works like the IIS you know: the **Connections** pane on the left shows the server and its websites, the middle shows the features of what you selected, and the **Actions** pane on the right shows what you can do with it.

## Add your first website {#first}

1. Select the server or **Sites** in the Connections pane, and choose **Add Website...** in the Actions pane.
2. Enter a name, and choose the folder that holds the website. See [What can I host?](websites#content) for which folder that is.
3. Choose a port. Port 80 is the normal port for http. When it is already in use, choose another one, such as 8080.
4. Choose **OK**, and then **Browse** in the Actions pane to see your website.

## Make it reachable for others {#reachable}

A new website can be opened on this computer at once. For visitors from other computers:

- The firewall of this computer must let them in. See [Visitors on other computers cannot reach the site](troubleshooting#unreachable).
- For a name such as `www.example.com`, make a DNS record at your domain provider that points to the internet address of this server, and enter that name as the host name of the [binding](bindings).
- When this server is behind a router, forward ports 80 and 443 of the router to this server.
- Use https for everything that is on the internet. See [Server Certificates](certificates).

## Get help {#help}

- Choose the blue question mark next to a field, page or window to read about it.
- Press **F1** to read about the field or page you are in.
- Something does not work? Start with [Troubleshooting](troubleshooting).

## Dark mode {#dark}

Is all the white too bright? Choose **View > Dark Mode**. It changes every window of the manager at once, only for you, and it is remembered. Choose it again for the classic look.

## After that {#next}

- Let the server [send you a message](notifications) when something is wrong.
- Let websites from GitHub [update by themselves](github#automatic).
- Make a [backup](backup) when everything works.
- Is the website on the internet? Run the [security check](security#check).
