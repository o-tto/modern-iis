# Configuration History

The server keeps the settings from before every change, up to 100 changes. That way you can always undo one.

## Undo a change {#undo}

- **Undo Last Change:** puts back the settings from before the newest change.
- **Go Back to Before This:** select a change, and go back to the moment before it. The changes after it are undone too.

Going back is a change itself, so you can undo that as well. This is about settings, such as websites, bindings and application pools. The files of your websites do not change.

## Edit the file yourself {#reload}

All settings are in one file, `modern-iis.json`. See [Where are my files?](components#files). After you edit it by hand, choose **Reload File**. The server checks it first: when there is a mistake in it, you see what is wrong, and the server keeps working with the old settings.

Until you do that, you cannot change settings in the manager, so that your own changes are never lost.
