# Backup

Puts everything of the server in one file: the settings, the certificates, passwords and tokens, and the files of all websites. Use it to keep a copy, or to move to another computer.

Choose **Back Up Server...** for one backup, or **Daily Backup...** to have it done by itself. Keep a copy on another computer or disk.

## Password {#password}

The file holds private keys and passwords, so it is always encrypted. Choose a password of at least 8 characters. Without it, nobody can open the backup, so keep it somewhere else than the file.

## Daily backup {#daily}

The server makes a backup every day at the time that you choose, and removes the oldest ones. The first one is made at once. When the computer was off at that time, the backup is made after it starts again.

When a backup fails, the server tries again every hour, and you get a [notification](notifications). Try once whether you can restore a backup, before you need it.

The backup is first put together on the disk of the server, so that needs room for one backup too. The server checks that before it begins, and never fills the disk.

## Folder {#folder}

A folder on the server that exists already, such as `D:\Backups` or `/mnt/usb/backups`. When you leave it empty, the backups are in the folder `backups` of the server. That helps after a mistake, but not when the disk breaks.

The server itself writes there, as **SYSTEM** on Windows and **root** on Linux. A shared folder of another computer often refuses SYSTEM. Several servers can use the same folder.

## With or without the websites {#sites}

Turn off **With the files of the websites** when those are very large. The backup then has only the settings, certificates and passwords. After restoring it on another computer, you put the files back yourself.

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
