# Error Pages

When something goes wrong, visitors see a plain page of the server. Here you can choose your own page instead.

## Your own page {#page}

Choose an HTML file on this computer for each error:

- **404 Not Found:** the address does not exist. Only used for static websites, because an app shows its own page.
- **403 Forbidden:** the visitor is not allowed in, for example because of [IP address restrictions](ip-restrictions).
- **429 Too Many Requests:** the visitor asked more than the [limit](limits#requests).
- **502, 503 and 504:** the app does not work, is stopped, or takes too long.

Put everything inside the one file. A picture or style sheet from the website itself does not work either when the website is down. You can put pictures and styles in the HTML, or keep it to text.

The server reads the file when the settings change. After you changed the file, choose **OK** here again.

## Maintenance page {#maintenance}

Shows a message instead of the website, while you work on it. Visitors get "Service Unavailable", so search engines know that it is only for a while.

On this computer itself you still see the website, to check your work. Do not forget to turn the page off: also look from another computer or phone when you are ready.
