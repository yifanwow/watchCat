<p align="center"><img src="assets/mascot/watchcat-logo-1536.png" width="140" alt="WatchCat"></p>

<h1 align="center">WatchCat</h1>

<p align="center">Finds and fixes memory leaks on Windows · Cyberpunk look · With Fegmi, your little assistant</p>

<p align="center"><a href="README.md">简体中文</a> · <b>English</b></p>

<p align="center">
  <a href="https://github.com/yifanwow/watchCat/releases/latest"><img src="https://img.shields.io/github/v/release/yifanwow/watchCat?style=for-the-badge&label=Download&color=ff2a4d&labelColor=1a0a0e" alt="Download the latest version"></a>
</p>

<p align="center">
  <a href="https://github.com/yifanwow/watchCat/releases/latest"><b>Download the latest version: installer (recommended), portable ZIP, optional module</b></a> ·
  <a href="https://github.com/yifanwow/watchCat/releases">All releases</a><br>
  <sub>Windows 10 / 11 · 33 MB · Nothing else to install · The app interface is currently in Chinese</sub>
</p>

![WatchCat main window](docs/main-capricorn.png)

## What it does

- **Shows what is getting worse**: not just who uses the most memory, but who keeps growing. Every program gets a stability rating (stable / slowly growing / suspected leak / high usage…) and a 24-hour trend.
- **Catches driver, handle and graphics resource leaks too**: it watches kernel memory pools, handle counts and GDI / USER objects. The kernel memory breakdown shows what uses the most and roughly how much looks leaked.
- **Fixes problems automatically**: a background check runs every 10 minutes. When something goes over its limit and you are away from the PC, WatchCat restarts only the part at fault, then checks that it recovered.
- **Shared rule library**: ready-made fixes for programs known to leak (NVIDIA, Logitech G HUB, ASUS Aura, Corsair iCUE, Steam…), updated daily.
- **Reduces background load**: right-click any program to give it low priority (Windows 11 efficiency mode). It keeps running but gives way to your game when the CPU is busy.
- **Shows what is writing to your drives** ([Disk Expert](#disk-expert)): how much each drive writes, which program does it, and how healthy the drive is.
- **Problem reports**: not sure what to do about a program? Generate a report in one click and send it to the developer.
- **Lightweight**: about 60 MB of memory and almost no CPU in normal use.

## Targeted fixes

Each program known to leak has its own card: its current size, how far it is from the limit, why it grows and how the last fix went. Fix it right away or change its settings.

![Targeted fixes](docs/fixes.png)

## Disk Expert

SSDs wear out as they are written to. Disk Expert records how much each drive writes, shows the ups and downs over the last 24 hours, 3, 7 or 30 days, and suggests why a spike happened.

- Two numbers per program: what the program reports, and **what really reached the drive**. They can be far apart. Click a drive to see which programs wrote to it (estimated from samples).
- Wear, spare blocks, media errors and total writes as reported by the drive itself, with an alert when they get worse or when writes are unusually high.
- It only records and alerts, and never closes a program. Included, with recording off by default; switch it on or off in the settings under "可选功能" (optional features).

![Disk Expert](docs/disk-expert.png)

## Fegmi, your little assistant

Fegmi keeps watch at the right of the main window. She waves hello, looks worried when she tells you about a problem, and is happy when all is well. Drag her around, resize her, or let her rest from the settings.

![Fegmi](docs/fegmi.png)

## Three themes

| Afterlife | Capricorn | Old Dream |
|---|---|---|
| ![Afterlife](docs/main-afterlife.png) | ![Capricorn](docs/main-capricorn.png) | ![Old Dream](docs/main-olddream.png) |

## More screenshots

| Context menu | Settings |
|---|---|
| ![Context menu](docs/menu.png) | ![Settings](docs/settings.png) |

![Targeted fix rules](docs/rules.png)

---

Requires Windows 10 / 11. All records stay on your PC and are never uploaded.
For ratings, how fixes work and the rule format, see [docs/GUIDE.md](docs/GUIDE.md) (in Chinese). Changes in each version are in the [changelog](CHANGELOG.md) (in Chinese).
Website: [watchcat.yifanovo.com](https://watchcat.yifanovo.com)
