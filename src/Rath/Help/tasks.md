# Scheduled Tasks

Does something for a website at a fixed time, such as cleaning up or sending a daily overview.

## Website {#website}

The website that the task belongs to. When the website is stopped, its tasks do not run. When it sleeps, it is started for the task.

## What a task can do {#kinds}

- **Visit an address of the website:** such as `/jobs/clean`. The server visits the app directly, so no [sign-in](sign-in) is needed. An answer with status 400 or higher counts as failed. The address is an ordinary part of your website, so let the app check that not everybody can use it.
- **Run a command:** such as `node cleanup.js`. It runs in the folder of the website, as the user of the website and with its [environment variables](application-pools#variables). It has the same rights as the website, and no more. A result other than 0 counts as failed.

A task that takes longer than an hour is stopped. A task never runs twice at the same moment.

## When {#when}

- **Every day at a time:** such as 03:00, in the time of this computer. When the computer is off at that moment, the task waits until the next day.
- **Every number of minutes:** counted from the last run.

Turn off **Enabled** to keep a task without running it. **Run Now** in the Actions pane also works for a task that is turned off.

**Last run** and **Result** show how it went. A failed task is also in the event log, and in your [notifications](notifications).
