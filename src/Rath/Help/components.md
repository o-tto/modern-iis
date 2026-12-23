# Components

## The server {#server}

The server runs your websites in the background. When it is installed, it starts together with the computer, before anybody signs in. You can close the manager; the websites keep running.

- **Running:** all is well.
- **Running until you sign out:** the server was started without installing it. The websites stop when you sign out.
- **Not running:** choose **Start**.

The server consists of a few programs with names such as Karen and Runkle. See [Processes and module names](modules).

## Update {#update}

The manager looks once a day for a new version. When there is one, **Update** appears here. You can also download the new file and open it. The daily look can be turned off in the **Help** menu.

- Your websites and settings stay. A copy is kept in the folder `backups`.
- The websites are unavailable for a moment while the server is replaced.
- When the new version does not work, the old one is put back by itself.

Install updates soon when the server is on the internet. .NET is inside Modern IIS, so the updates of Windows or Linux do not renew it.

## Git, .NET SDK and Node.js {#tools}

Only needed to build [websites from GitHub](github). **Install** gets them with winget on Windows and with apt or dnf on Linux. On Linux, **Access lists** is there too: it lets websites run from your home folder.

## Remove Modern IIS {#remove}

Choose **Remove Modern IIS...**. You can also open `uninstall.cmd` (Windows) or `uninstall.sh` (Linux) in the installation folder. The websites stop, but their files and all settings stay on the computer. When you install it again, everything comes back.

## Where are my files? {#files}

The settings are in one folder:

- **Windows:** `C:\ProgramData\ModernIIS`
- **Linux:** `/var/lib/modern-iis`

In it are the settings file `modern-iis.json`, and folders for certificates, logs and copies from before each update. Websites from GitHub are in the folder `sites`, with the data that the apps saved. The easiest copy of all this is a [backup](backup).

The program itself is in `C:\Program Files\Modern IIS` or `/opt/modern-iis`.
