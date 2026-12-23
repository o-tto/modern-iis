# Backup

Puts everything of the server in one file: the settings, the certificates, passwords and tokens, and the files of all websites. Use it to keep a copy, or to move to another computer.

A backup is made when you choose it, and not by itself. Keep it on another computer or disk.

## Password {#password}

The file holds private keys and passwords, so it is always encrypted. Choose a password of at least 8 characters. Without it, nobody can open the backup, so keep it somewhere else than the file.

## Restore a backup {#restore}

Choose **Restore Backup...** on the page of the server. This replaces all websites and settings of this server.

- **On the same computer:** the folders of the websites that are still there stay as they are. Only missing ones are put back. To get old files back, first rename the folder yourself.
- **On another computer:** websites whose folder does not exist there are put in the folder `sites` of the server.

Databases on another server are not in the backup. For an app that is saving data while the backup is made, stop the website first, so that the files belong together.

## Move to another computer {#move}

1. Install the same version of Modern IIS on the new computer.
2. Choose **Back Up Server...** on the old one, and copy the file.
3. Choose **Restore Backup...** on the new one.
4. Check the websites there. Then change the DNS records or your router, and stop the old server.

You can move between Windows and Linux, but folders outside the server and apps that were made for one of them need a look.
