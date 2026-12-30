# Claude usage widget

A small Windows widget that shows how much of your Claude 5-hour and weekly limits you have used, and when each one resets.

This is an unofficial personal project. It is not made or supported by Anthropic.

**[Download for Windows](https://github.com/312-s58/Claude-Usage-Meter/releases/latest/download/ClaudeUsageWidget.exe)**

Free for life. If you paid for it, please request a chargeback.

![The widget in the top right corner of a desktop, showing 5-hour and weekly usage](docs/desktop.png)

![The widget at full size and compact, in dark and light mode](docs/looks.png)

The pictures show sample numbers.

## What you need

- Windows 11, or Windows 10 version 1809 or newer, 64-bit. It has not been tried on a regular Windows 10 PC.
- A paid Claude plan.
- Claude Code. If you have opened the Code tab in the Claude desktop app, you already have it. If not, [install it](https://code.claude.com/docs/en/setup).

## How to use it

1. Download the widget and open it. Windows may warn you because the file is not signed.
2. Click **Sign in** and approve it in your browser. A black window opens while you do this, which is normal.
3. Drag the widget to move it, click the arrow to make it compact, or right-click it for **Settings** and **Exit**.

## Good to know

- Claude Code handles the sign-in. The widget does not read your password or login token. The sign-in is kept in `%USERPROFILE%\.claude-usage-widget`, so do not share that folder.
- It checks your usage every 5 minutes, which uses no tokens. A Claude update could break it.
- To build it yourself, run `powershell -ExecutionPolicy Bypass -File .\build.ps1`.

## License

Use it at home or at work, change it and share it, but do not sell it, make money from it or pass it off as your own. That includes changed copies. Every copy must keep the [license](LICENSE.md) and its copyright line.
