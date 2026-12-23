# Static Files

How the server sends the files of a website that is only files. An app decides this itself, so this feature is only there for static websites.

## Start page {#start}

The file that visitors get when they open a folder instead of a file. Normally that is `index.html`. Enter only the name of a file, such as `default.htm`.

## Show the contents of folders {#browse}

For a folder without a start page, visitors see a list of its files and folders, to download them. Without this option they get "Not Found".

Everybody who can open the website then sees every file, so check what is in the folder. Files that begin with a dot, `appsettings` files and files that end with `.config` are never shown or sent. To let only some people in, use [Sign-in](sign-in).

## File types {#types}

The server only sends files of which it knows the type, and tells the browser which type it is. All usual types are known. When a file gives "Not Found" although it is there, add its type, one per line:

    .glb model/gltf-binary
    .log text/plain
    .dat application/octet-stream

This is called the MIME type. With `application/octet-stream`, a browser saves the file and does not show it.
