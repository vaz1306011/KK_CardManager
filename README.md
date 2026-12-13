# KK Card Manager

[繁體中文](README.zh-TW.md)

A standalone manager for Koikatsu character and scene cards. It works directly on the card folders in the game's `UserData`.

> The interface is in Traditional Chinese.

## Installation

Download `KK_CardManager.exe` from [Releases](../../releases/latest) and run it. No separate .NET install is needed.

## How it works

The folder structure itself is the tag data. There is no separate database, so the folder tree still makes sense in the game when the tool isn't running:

- **Category**: a folder under the section root (for example `UserData\chara\female`), such as `作者` (author) or `作品` (work)
- **Item**: a subfolder inside a category folder; items can be nested (for example `作品\#遊戲\SomeWork`)
- **Tag**: a card has a tag when it has a hard link in `Category\Item\`
- All locations of the same card are hard links to one physical file, so they take no extra space
- Cards without any tag go to the unsorted folder (`temp` by default)
- **Favorites**: the favorites folder (`作者\#Fevorite` by default) is not an author item but a separate mark
  - A card with a hard link in the favorites folder is a favorite card. Toggle it from the ★ column (Ctrl+D); changing the author doesn't affect it
  - A junction pointing to an item folder, inside the same-named favorites folder of that item's category (for example `作者\#Fevorite` or `作品\#Fevorite`), is a favorite item (for example a favorite author or work). Toggle it by right-clicking the item on the left. Favorite items of other categories that used to be in `作者\#Fevorite` are moved automatically

## Features

- An Explorer-like list: thumbnail, name, size, last modified, import time and a column for each category's tags, all sortable. Selecting an author or series on the left hides that column
- The scene section also has a scene time column: the animation length set in the scene's Timeline, blank for cards without Timeline data
- Tag menu at the top: tick items of each category for the selected cards (a category can have several, for example multiple authors or works). Items the cards already have are listed first; you can search or type a new item
- Filter by category / item on the left. An item includes the cards in its subfolders, and the tree has its own search box
- Drag the selected cards onto an item on the left to tag them with it, or onto "favorite cards" to favorite them; hovering over a collapsed item expands it
- Right-click an item on the left: toggle favorite, open the folder, rename it (card tags and favorites are updated too), open / edit its website, delete it
- Right-click a category on the left: open its folder, rename it (the folder is renamed too when it has the same name), delete it (its folder and cards are kept); the menu only lists what you can do
- Right-click a category or item on the left to add a subcategory under it; right-click empty space in the left tree to add a category; drag categories to reorder them
- Right-click a card:
  - Edit tags, find cards with the same tag
  - Rename the file (F2): every hard link of the card is renamed together
  - Change the character name: rewrites the name stored in the card
  - View outfits: lists the clothes of each outfit with their names and the thumbnails from the in-game menu (both base game and mod clothes), so you can tell which outfit is which
    - The "遊戲預覽" (game preview) switch at the top of the main window is on by default: CharaStudio is started on a hidden desktop as soon as the app opens and kept running, and the switch shows its current state (starting, ready, rendering…). While it is on, the app renders how each outfit really looks in game (the card's colors, MaterialEditor and other plugins are applied). When viewing outfits, cards that haven't been rendered yet are rendered in the background, and rendered images are kept. `KK_CardManager.Renderer.dll` is installed into the game's `BepInEx\plugins` and `KK_CardManager.RenderPatcher.dll` into `BepInEx\patchers`; their preview parts only do anything when KK_CardManager starts CharaStudio. The background CharaStudio doesn't load plugins that rendering doesn't need (translation, search, video recording, developer tools and so on), and uses almost no GPU or CPU while waiting for work. The switch position is remembered: if it was off, CharaStudio isn't started on the next launch. The background CharaStudio closes only when the switch is turned off or KK_CardManager exits
    - When outfits are in the wrong slots (e.g. the gym clothes in the school uniform slot), reorder them with ▲▼ or "交換…" (swap) and click "套用順序" (apply order) to write the card. Each outfit moves together with its accessories and makeup, plus the per-outfit data of plugins such as MoreAccessories, MaterialEditor, KCOX and ABMX; before writing, the app checks that reordering back gives a file identical to the original. Plugin data it doesn't recognize is listed in a warning first
  - Open / edit its website
- Websites of character cards are matched from the file name automatically, for example `KK_014000.png` → bepis db and `125552181_p4.png` → pixiv. You can also set or clear them by hand
  - The URL is stored in an NTFS alternate data stream of the file, so the card content isn't changed and the URL follows the card through renames, moves and hard links
- Drop cards or folders to import them: if an identical card already exists it is selected instead; new cards go to the unsorted folder, and are also added to the item (or the favorite cards) currently selected on the left, or to the item you drop them on
- "類別設定" (category settings): the test folder, the favorites folder, and how the card menu shows "尋找相同" (find same)
- Sections: female characters, male characters, scenes, coordinates (outfits)
- Deleting a card moves all of its locations to the Recycle Bin
- History: every action that changes cards (tags, favorites, the test folder, renaming files, changing the character name, KK / KKS conversion, outfit order, websites, deleting, importing, and renaming / deleting / favoriting items or setting their website) is recorded. Ctrl+Z undoes and Ctrl+Y redoes; "歷史紀錄…" (history) at the top lists the last 20 actions, and clicking one goes back to before it (undone actions are faded; clicking one redoes up to it). The history survives restarting the app
  - Cards deleted, modified, added or moved outside the app (in the game or in a file manager) are found when refreshing or switching back to the app, recorded as one action, and can be undone too
  - The game saves a card by overwriting the file, so the old content is gone afterwards. KK_CardManager therefore installs (or updates) `KK_CardManager.Renderer.dll` in the game's `BepInEx\plugins` (and the preview patcher in `BepInEx\patchers`) when it starts, which backs up a card before the game overwrites or deletes it; for changes without a backup only the card's locations can be restored
  - The content of cards before they were rewritten or deleted is kept in `%LocalAppData%\KK_CardManager\history`; above 2 GB the oldest actions are dropped

Shortcuts: Ctrl+Z undo, Ctrl+Y redo, F5 refresh, Ctrl+F search, F2 rename file, Del delete, double-click to open the file location.

## Notes

- Hard links only work within the same NTFS drive
- Import time is the file creation time; for older cards it's when they were copied in
- Junctions and symbolic links are skipped while scanning, so no folder is counted twice
- Changing the character name rewrites the card file, so its hash changes
- URLs stored in alternate data streams are lost when cards are copied to a non-NTFS drive or packed into a zip

## Building

Requires the .NET 10 SDK or newer.

```
dotnet build -c Release
```

To package a self-contained single exe, the same as the one on Releases (requires GNU make; the MinGW command is `mingw32-make`):

```
make publish
```

The result is `publish\KK_CardManager.exe`. Use `make publish OUT=folder` to put it somewhere else.

Settings are stored in `%AppData%\KK_CardManager\settings.json`.
