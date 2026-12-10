



# Ready Radio

Called Ready Internet Radio and Music Player before version 1.1.0. Installing 1.1.0 or later over it updates it in place, under the new name; your stations, settings and recordings carry over.

A Windows desktop app for finding, collecting and playing internet radio stations, and the music on your PC. The app is a radio, in two styles: a modern one that shows the song's album art or a projectM music visualizer, and a vintage table radio. Behind it is a library for finding and organizing stations. In **Widget mode** the radio sits on the desktop as a widget instead.

https://github.com/user-attachments/assets/db1c575f-2e01-4e6c-a35d-f75d1dc888a7

## Screenshots

**Make it yours.** Panel finishes, VU meter and analyzer looks, units that stand on feet, and backlight colors and effects. Left to right: walnut with amber meters, carbon fiber with synthwave meters and its units on feet, and the vintage table radio.

![Three radios side by side: walnut with amber VU meters and a cyan analyzer, carbon fiber with blue synthwave meters and a pink synthwave analyzer, its units standing on feet, and the vintage wooden table radio with amber meters and a rainbow analyzer](docs/screenshots/themes.png)

<table>
  <tr>
    <td width="50%"><img src="docs/screenshots/album-art.png" alt="The modern radio showing a song's album cover, title, artist and album, with the tuning bar and power key in the cover's red"></td>
    <td width="50%"><img src="docs/screenshots/visualizer.png" alt="The projectM visualizer spread across the whole modern radio"></td>
  </tr>
  <tr>
    <td><b>Album art</b> for the song that's playing, with its album and year. The play key and tuning bar take the cover's color.</td>
    <td><b>Visualizer.</b> projectM's Milkdrop presets, in place of the album art or spread across the whole radio.</td>
  </tr>
</table>

**Pick a station off the map.** Every station in the directory with a location, about 25,000. Hover over a dot to see the station and the song it's playing; click it to play.

![The World map page zoomed in on Europe, with a station's details and current song shown over its dot](docs/screenshots/world-map.png)

**Weather alerts** (in the US, once you turn them on). When the National Weather Service issues an alert for your area, the WX key blinks in the alert's color. Hover over it for the alert, or open **Local weather** for the details and your local weather stations.

<p align="center"><img src="docs/screenshots/weather-alert-radio.png" width="560" alt="The radio's WX key lit red, with a tooltip: High Wind Warning until 4:00 PM"></p>

![The Local weather page with a flood warning expanded to show the weather service's full text, the area, and four nearby weather stations](docs/screenshots/weather-alert-details.png)

**Your library.** Favorites, star ratings, play counts and your own lists, sorted however you like.

![The Stations page sorted by rating, with favorites starred and lists in the sidebar](docs/screenshots/library.png)

**Discover.** Search about 64,000 stations from the Radio Browser directory by name, genre, country, language, format and quality.

![The Discover page filtered to jazz stations](docs/screenshots/discover.png)

**Light or dark.** The library follows the Windows theme, or pick light or dark.

![The Favorites page in the light theme](docs/screenshots/library-light.png)

## Install it

Download **`ReadyRadio-Setup-<version>.exe`** from [Releases](https://github.com/seenixh/ReadyRadio/releases) and run it. It installs for your Windows account only (no administrator needed), with a Start menu shortcut. Uninstall from Windows Settings › Apps; your stations, settings and recordings are kept.

It includes .NET, so nothing else needs installing. Windows 10 (version 1809 or later) or 11, 64-bit. The installer isn't code-signed, so SmartScreen may say "Windows protected your PC" the first time: choose **More info › Run anyway**.

The first launch can take 10–20 seconds while Windows scans the audio engine's files. After that it starts in about a second.

On a new install the radio opens on its own: the modern radio with the world map, VU meters, spectrum analyzer and equalizer on, sized to your screen and centered on it. All of it takes up about 55% of the screen's height, so it looks the same size on a small laptop as on a big monitor, at any display scaling (up to the extra large size). On a screen too short for all of it even at the smallest size, the world map starts off. Make it bigger or smaller by holding **Ctrl** and scrolling over it, or with **Size** in its right-click menu. Click the library key on its title bar for the library. Both world maps, the radio's and the library's, show every station in the directory from the start: the app fetches them as it first starts.

A new install also starts playing **WFDU 89.1**, Fairleigh Dickinson University's station in Teaneck, New Jersey, and keeps it in your library. The radio's screen shows the album art (switch to the visualizer with **V** or the screen's switch), and dots you click on the world maps aren't marked until you turn on **Mark the dots I click**. Press the power key with nothing in the library and the radio just comes on, with the most popular station from your country (as set in Windows) among the map's stations; **NEXT** and **BACK** step through the next most popular.

**Updates install by themselves.** A minute after the app starts, and every 12 hours while it runs, it asks GitHub for the newest release. When there's a newer version, it downloads that release's installer in the background and keeps it only if it matches the SHA-256 checksum published with it. The update then installs with no windows or questions when you close the app (**Exit** from the notification-area icon, or closing the radio when it doesn't keep playing in the notification area). When Windows starts the app at sign-in and an update is waiting, it installs first and the app comes back by itself a few seconds later. If Windows is shutting down, the update waits for next time. Your stations and settings are never touched. Updates are always on. **Settings › About** shows the version and whether an update is waiting, and has **Check for updates now** and a link to the app's repository on GitHub, [github.com/seenixh/ReadyRadio](https://github.com/seenixh/ReadyRadio), with its source code and every release. Versions before this one can't update themselves: install the next release by hand once.

## Build it

Needs the .NET 10 SDK. To run it from source:

```powershell
dotnet run --project src\InternetRadio -c Release
```

To build the installer (also needs [Inno Setup 6](https://jrsoftware.org/isdl.php)):

```powershell
powershell -ExecutionPolicy Bypass -File tools\publish.ps1
```

This publishes the app with .NET included to `dist\ReadyRadio` and builds `dist\ReadyRadio-Setup-<version>.exe`, with its SHA-256 checksum. The version comes from `<Version>` in `src\InternetRadio\InternetRadio.csproj`.

The visualizer uses [projectM](https://github.com/projectM-visualizer/projectm) 4.1.8. Its DLLs are already built into `src\InternetRadio\native\x64`. To rebuild them from source, run `tools\build-projectm.cmd`. It needs CMake, Ninja and the Visual Studio C++ build tools.

The visualizer's presets and textures are too big for this repository. To include them in a build, put them in a `third_party` folder next to `src`:

- `third_party\cream-of-the-crop.zip`: the presets from [presets-cream-of-the-crop](https://github.com/projectM-visualizer/presets-cream-of-the-crop), zipped with the style folders (Dancer, Fractal and so on) at the top of the zip.
- `third_party\textures\presets-milkdrop-texture-pack-master\textures`: the `textures` folder from [presets-milkdrop-texture-pack](https://github.com/projectM-visualizer/presets-milkdrop-texture-pack) (extract its zip into `third_party\textures`).

Without them the app still builds, but they're left out.

## What it does

**Find stations (Discover).** Search about 64,000 working stations from the free [Radio Browser](https://www.radio-browser.info) directory.
- Filter by country, genre, language, format and quality, or use quick picks: popular, trending, local, high quality, surprise me.
- Preview any station before adding it.
- Add one station, all shown, or download thousands at once with **Bulk download**.
- **Add 100 popular stations** fills an empty library in one click.

**Organize (library).**
- **Stations** in the sidebar has two tabs: **All stations** (your library) and **Local stations**. **History** has three: **Song history**, **Recently played** and **Most played**. **Favorites** has a page of its own.
- Drag a tab left or right to put the tabs in the order you like; the first tab is the one the sidebar item opens, so put the one you use most first. You can also right-click a tab and choose **Move left** or **Move right**, or press **Ctrl+Shift+Left/Right** on the selected tab. The order is kept.
- Click a column's heading to sort by it: once for A to Z or lowest first, again for the other way round, and a third time to go back to the page's own order. **Shift**+click another heading to sort by it within the first. Drag a heading left or right to move its column.
  - **Hide columns**: right-click any column heading for **Columns to show**, with a tick for each column. Untick the ones you don't want and tick them to bring them back; the menu stays open, so you can change several at once. **Show all columns** brings them all back. The last column showing can't be hidden. The library's station pages (All stations, Favorites, your lists, Recently played, Most played) share one choice, the way they share their column order; every other page has its own.
  - Every page keeps its sort, its column order and its hidden columns until you change them, also after a restart. That's every page with a list: the library's, **Discover**, **Local stations**, **Local weather**, **My music**, **Song history**, **Liked songs** and **Recordings**. The library's pages (**All stations**, **Favorites**, your lists, **Recently played** and **Most played**) share one column order, and each has its own sort.
  - While one of your lists is sorted by a column, the ↑ ↓ buttons that reorder it are off. Click the heading until its arrow goes away to see the list in your own order again.
- **Recently played** and **Most played** show every station you've played, whether it's in your library or not. A play counts once the station actually starts playing, so one that never connects stays off the list. Songs from **My music** and the weather band's stations are left out. Up to 200 stations that aren't in your library are kept; the ones played longest ago go first.
  - The **Library** column says whether each station is **Added** or **Not added**; click its heading to sort by it (each group stays in order of when it was played, or how often). The box beside the search shows only the stations **Added**, only the ones **Not added**, or both.
  - Right-click a station that isn't in your library and choose **Add to library**: it keeps its plays. Making it a favorite, putting it in a list or on a preset button, or editing it adds it too.
  - A station you remove from your library stays in **Recently played** and **Most played**, as not added.
  - Right-click a station and choose **Remove from Recently played** (or press **Del** on one that isn't in your library) to forget that you played it; one in your library stays in it. **Clear Recently played** under **More** forgets every play. The two pages share the same plays, so a station removed from one leaves the other too.
- **Song history** keeps every song heard in the app, the newest 2,000: the titles stations announce, on any station, in your library or not (not the weather band's), and the songs you play from **My music**. To keep only the stations' songs, turn off **Song history keeps the songs you play from My music** in **Settings** (under **Your library**); the My music songs already there are hidden, and come back if you turn it on again.
  - The **Library** column says whether the song's station is **Added** to your library or **Not added**; songs from My music count as added. Click its heading to sort by it. It changes when you add or remove the station. The box beside the search shows only the songs from stations **Added**, only the ones **Not added**, or both.
  - Right-click a song and choose **Play this station** to hear its station again, also one that isn't in your library, or **Add station to library** (for one that isn't).
  - **Export** saves the list as a text file or a CSV; the CSV has a **Library** column too.
- Your own lists: drag stations onto a list in the sidebar.
- Search, filter, edit, and add a stream by URL.
- **Check status** finds dead stations; remove them in one click.
- Import and export M3U, PLS and backups of your stations. A backup also holds your song history and the stations you've played that aren't in your library; restoring one adds what isn't here yet and removes nothing. To save everything else too, use **Export** (below).

**Listen.**
- Plays MP3, AAC, Ogg/Opus, FLAC, HLS and playlist URLs, using LibVLC.
- Shows what's playing and keeps a song history, with buttons to look a song up on YouTube, Spotify or the web. Song titles are read from the stream itself when the audio engine doesn't report them.
- Shows the album cover for the song that's playing (see **Album art** below).
- 10-band graphic equalizer (see **Equalizer** below), network buffer setting, and automatic reconnects. A station that drops, or sits connecting or buffering for about 10 seconds without getting anywhere, is started again, with **Reconnecting** on the radio; each try waits a little longer, for a station that's only slow. After three tries the radio says it couldn't connect, so you can move on to the next station.
- **Level out loudness** (in **Settings**, on by default) evens out how loud stations are, so switching stations doesn't mean reaching for the volume. It turns loud stations down and quiet ones up, by at most 10 dB, towards the middle loudness of the stations you play. The volume slider stays where you put it. Each station's loudness is remembered, so next time it starts at the right level straight away. Songs in My music play as they are. It listens only to this app's sound, so it needs Windows 10 version 2004 or later.
- **Play through** (in **Settings**, or **Sound** in the radio's right-click menu) picks the speakers, headphones or Bluetooth speaker the app plays through, instead of always using the Windows default. The choice is kept. If that device isn't connected, the sound goes to the Windows default.
- The heart in the player bar and on the radio keeps the song that's playing in your **Liked songs** (see below).
- Media keys and the Windows media overlay work while the app is in the background.

**My music.** Play the songs on your PC alongside the radio. Open **My music** in the sidebar.
- **Add folder** adds a folder and everything in its subfolders; **Add files** adds songs one at a time. You can also drop folders or songs from File Explorer onto the page. The files stay where they are.
- Plays MP3, FLAC, AAC/M4A, Ogg, Opus, WAV, WMA, AIFF, APE, WavPack, MKA and Musepack.
- Shows each song's title, artist, album, year, genre and length, read from the file's tags (or its file name when it has none). Search finds songs by any of these.
- Double-click a song, or press **Enter**, to play it. **Play** starts from the top and **Shuffle** plays in random order. Next and previous follow the list as it's sorted, and the next song starts when one ends.
- While a song plays, the player bar shows a seek bar: click or drag to jump around in the song.
- Songs play through the meters, analyzer, equalizer and visualizer like any station. The cover comes from the file, or from a `cover.jpg` or `folder.jpg` beside it, and is looked up online like a station's song when there's none.
- **Scan again** picks up songs added to or changed in your folders; the app also checks when it starts. **Remove** (or **Del**) takes songs out of My music, and the **✕** on a folder takes the whole folder out. Neither deletes any files.
- On the radio, the **My music** band tunes through your songs.

**Liked songs.** Keep the songs you like. Open **Liked songs** in the sidebar.
- Click the heart in the player bar or on the modern radio, press **LIKE** on the vintage radio, or press **Ctrl+L** (or **H** on the radio, or right-click it and choose **Like this song**). The heart fills in while a liked song plays; click it again to take the song back out.
- Each song is kept with its artist, title, album, year, cover, station and when you liked it. The cover is saved with the song, so it stays after the album art cache drops it. Unlike the song history, nothing drops off.
- In **History > Song history**, right-click a song and choose **Add to liked songs**.
- Search by song, artist, album or station. Double-click a song to find it on YouTube. The buttons and the right-click menu also play the station, find the song on Spotify or the web, copy it, or remove it (**Del**). **Export** saves the list as a text or CSV file.

**Rate your songs.** Give any song one to five stars, or from a quarter star up in quarter-star steps if you turn on partial stars.
- The stars sit beside the song in the player bar and on the modern radio, and in a **Rating** column in **My music**, **Liked songs** and **Song history**.
- Click a star to give that many stars. The stars light up under the mouse to show what a click gives. Click the same rating again to clear it.
- For finer ratings, turn on **Rate songs and stations in partial stars** in **Settings** (it's off at first). Each star is then split into four: click the left part of a star for a quarter, further right for a half or three quarters, or its right edge for the whole star. Turning it off again doesn't change ratings you've already given.
- A rating belongs to the song (its artist and title), so a song rated on the radio shows the same stars in My music and the other lists. Sort My music by **Rating** to see your favorites first. The ratings are kept by the app; your music files aren't changed.
- Stations can be rated the same way, in the **Rating** column of **All stations** (and Favorites and your lists) and **Local stations**. A station keeps its stars wherever it's listed: rate a local station and it still has them after you add it to your library. Sort by **Rating** to put your best-rated stations first.

**Scheduled recordings.** Record a show at a set time. Open **Recordings** and click **Schedule a recording…**.
- Pick the station, then **Once, on** a date or **Every week** on the days you choose, the start time and how long (15 minutes to 6 hours).
- Each recording has its own connection to the station, so it runs alongside whatever you're listening to: you can change stations or stop the radio while it records. If the stream drops, it reconnects and carries on in a new file until the show's time is up.
- A notification says when a recording starts and when it's saved. The list shows when each one records next. Switch a schedule off with its check box, or press **Stop** to end a recording early.
- The app needs to be running, but it can sit in the notification area. If the PC was asleep or the app was closed at the start time, it records what's left of the show once it's back. A one-off recording that was missed altogether is switched off.

**Local stations.** The radio stations that broadcast near you, in a group of their own. Open **Stations** in the sidebar and choose the **Local stations** tab.
- The list fills itself. Set your area once with **Change area**: type your **ZIP code** (or postal code, in about 70 countries), click **Use my location**, or pick your country and state, and a town if you like. Then choose how far to look, from 20 to 150 miles (30 to 240 km). The area is shared with **Local weather**.
- The app finds the stations within that distance of you, plus the ones listed in your state or town. Many stations have no map position in the directory, only a state, so the ones listed in a neighbouring state count too when most of that state's stations are within your distance. Near New York City, for example, that takes in New Jersey and Connecticut but not Pennsylvania.
- It looks again every 3 days and whenever you change your area, or click **Search again**. The most listened-to stations come first, each with where it is and, when the directory knows its position, how far away.
- Play a station, add it (or **Add all to library**), make it a favorite, or search the list by name, genre or place. Next and previous step through the list.
- On the radio, the **LOCAL** band tunes through them.
- Only your area (rounded to about 10 km when it comes from your location or ZIP code) is sent, to the Radio Browser directory. A ZIP or postal code is looked up once with Zippopotam.us to find where it is.

**Local weather.** Finds weather stations for your area.
- Includes NOAA Weather Radio and other weather services, plus stations that carry local weather.
- Set your area by ZIP or postal code, or by country, state or region and town, and choose how far to look (20 to 150 miles). Or click **Use my location**: the location is rounded to about 10 km and stays on this PC.
- **Near me** shows stations close to you; when none are found it shows the whole country. **All of {country}** and **Everywhere** widen the search.
- On the radio, the **WX** key plays them, and **BACK** and **NEXT** step through them. If none are known yet it searches first, and if it still finds none it opens **Local weather** so you can set your area.
- With **Weather alerts** on, the alerts for your area are listed at the top of the page; click one for its details.
- The search runs again every 3 days, or click **Search again**. The directory lists only a few hundred weather streams, so many areas have no local station.

**Weather alerts.** Warnings, watches and advisories for your area from the US National Weather Service, on the radio. They're off until you turn them on in **Settings** (**Weather alerts**), because while they're on, your area is sent to the weather service.
- They use the area set on **Local weather**, by ZIP code or with **Use my location**, rounded to about 10 km. The weather service is asked every 5 minutes while the app runs. Alerts are for the United States and its territories only.
- A new alert makes the radio's WX light blink in the alert's color: red for a warning, orange for a watch, yellow for an advisory. On the vintage radio it's a pilot bulb above its keys, there all the time and dark until an alert comes. Press **WX** (it plays your local weather station, where NOAA Weather Radio reads the alert), or open **Local weather**, and the light stops blinking and stays on until the alert ends.
- Hover over the WX key for the alerts, or right-click the radio and open **Weather**: the alerts, which ones to show (warnings only, warnings and watches, or everything), notifications, whether severe alerts interrupt the broadcast, and turning alerts off. **Local weather** has each alert's details and what to do.
- A Windows notification tells you when a new alert arrives; click it for **Local weather**. You can turn notifications off and keep the light.
- **Severe weather alerts interrupt broadcast** (in **Settings**, or **Severe alerts interrupt broadcast** in the radio's **Weather** menu) is off until you turn it on. Then, when a new warning the weather service rates severe or extreme arrives while the radio is playing, such as a tornado, severe thunderstorm or flash flood warning, the radio switches to your local weather station, leaving the band as it was. Press **WX** or the band key once to go back to what was playing. **Interrupt for** chooses which warnings do it: severe and extreme, extreme only, or severe only. Watches and advisories never interrupt, and an update to a warning that already interrupted doesn't interrupt again. With the radio hidden, the app switches to the weather station all the same.
- To take the WX key off the radio, untick **Show the WX key** in **Settings**, or in the radio's **Weather** menu. The weather band is still in **Band**, and **X** still plays your local weather. On the vintage radio the bulb moves over to sit above **BAND**.
- It only works while the app is running and online, and the weather streams can lag or drop, so it doesn't replace a weather radio or your phone's emergency alerts.

**World map.** Shows stations as dots on a map of the world. Open **World map** in the sidebar.
- **Your stations** shows your library. **Every station** shows the roughly 25,000 stations in the directory that have a location; your own stations are in the accent color.
- Every station is its own dot. Scroll to zoom in on an area (the map grows around the mouse pointer, so whatever's under it stays there), drag to move, double-click to zoom in, and use **+**, **−** and the globe button to zoom or see the whole world. The dots grow as you zoom in.
- Stations that share a spot (often a city or a country's center) sit on a spiral around it that grows with the map: from afar a big crowd is one blot, and the closer you zoom, the further apart its dots move, until each one stands clear with its mark.
- Hover over a dot to see the station: its name, where it is, its genres and stream quality, and the song it's playing when the station shares it.
- Click a dot to play the station; click it again to stop. Next and previous then step through the stations nearest to it. The playing station has a ring around its dot.
- Right-click a dot to add the station to your library, make it a favorite or open its website.
- Type in **Find on the map** to show only stations whose name, genre, country or language matches; the map moves to them.
- When the directory doesn't know where a station is, it sits on its country as a hollow ring ("Somewhere in …").
- **Key**: move the mouse over the map and a **Key** button shows in the bottom left corner. It opens the key, which says what each kind of dot means and stays open (even after the app restarts) until you close it with its **×**.
- With **Mark the dots I click** on (it's off on a new install), every dot you click is marked, so you can see which stations you've tried: a line through the dot, or, if you pick **By changing the dot's color** in the key, a violet dot. The hover card says **Clicked before**. The marks show on the radio's map too, and in both **Your stations** and **Every station**.
- The key counts the stations you've clicked and the ones you haven't yet, with the percentage of each, out of all the stations on the map. Turn off **Mark the dots I click** to stop marking (the marks made so far stay, and the choice of a line or a color is grayed until you turn it back on), **Hide all marks** to keep them but show every dot as not clicked, **Clear all marks** to start over (a warning says all of them are about to be cleared, and you can cancel), or right-click a dot and choose **Remove the clicked mark** for just that one. A dot's right-click menu has the same choices, on this page and on the radio's map.
- The map outlines come with the app, so moving around the map sends nothing over the internet. The directory's list is downloaded once and kept on this PC for a week (**Update list** fetches it again). To place your own stations, the app sends their directory IDs only.
- To show the song, the app asks that station's own server for its current title after you've hovered over the dot for about half a second, the same way the player reads titles. It remembers the answer for a minute.

**The radio.** The app's main window, or a widget on the desktop. Pick its style in **Settings** or from its right-click menu.
- **App mode** (the default on a new install): the radio is the app. It has a title bar along the top of whatever is on top of it (the map, meters, analyzer or equalizer, or the radio itself), with the app's name and three keys: open the library, minimize, and close. Drag the title bar to move the radio. It has a taskbar button, and the app's shortcut, starting it again and clicking the tray icon all bring the radio up. The title bar keeps its size when you make the radio bigger or smaller. On the modern radio it's a dark strip on the metal, with a groove below it like the other units; on the vintage radio it's the top of whatever it's on, with ivory keys: on the radio, the cabinet reaches up under it, so it's the cabinet's own wood or panel finish with its round corners; on a unit, it's that unit's finish, with corners as round as its. Its three keys show only while the pointer is over the radio, and fade away when it leaves.
- **Close** follows **Keep playing in the notification area when I close the window** in **Settings**: on, the radio goes away and keeps playing in the notification area (click the tray icon to bring it back); off, the app exits. The library works the same way: closing whichever of the two is left open does it.
- **Widget mode**: the radio sits on the desktop with no title bar and stays off the taskbar, the way it always did before 1.1.0. The app's shortcut and the tray icon open the library instead. Turn it on or off with the **Widget mode** button at the bottom of the library (it says **On** or **Off**), the **Widget mode** box in the **Radio** section of **Settings**, or **Widget mode** in the radio's right-click menu. The radio stays where it is when you switch. In widget mode the menus say **Hide radio** where app mode says **Minimize**. In either mode, **Ctrl+W** in the library shows or hides the radio.
- If you update from a version before 1.1.0, the radio stays a widget, and a notification says how to switch.
- **Resize it** by dragging the small grip just past its bottom-right corner (it shows when the mouse is over the radio), or hold **Ctrl** and scroll over it. It keeps its shape and its top-left corner stays put. It goes from 50% to 160% of its full size, and never past the edge of the screen. The presets (small, medium, large and extra large) are still in **Size** in the right-click menu and in **Settings**, which show an in-between size as a percentage.
- **Put the pieces in any order**: point at the radio or one of its units (map, meters, analyzer or equalizer) and a grip of six dots shows on its left edge, halfway down, grayed out until you point at the grip itself. Press it and drag up or down: the piece lifts off and floats over the others, a little bigger and with a deeper shadow, and the others make room as it passes them. Let go and it settles into its new place. The radio stays where it is on the screen meanwhile. The order is kept. Dragging is how a unit goes above or below the radio: the menus and **Settings** have no choice for it.
- **Modern** (the default): one LCD screen behind glass, set into a brushed-metal panel. It shows the album art, the song (a title too long for one line goes onto two, in smaller type), the artist with the album and year after them in smaller, dimmer type, a tuning bar, and controls like the equalizer's: gloss black keys like a car head unit's, formed together in one bar under a chrome trim (previous, power, next, favorite, like and random, split by thin seams, with a preset button joined under each), and a volume fader. The metal matches the VU meters' look until you choose a **Panel finish**; the keys stay dark on every finish, and the power key's symbol and the tuning bar take the album cover's color. A groove stamped right across the metal sets each unit on the panel (map, meters, analyzer, radio, equalizer) apart from the next, so they look stacked. For a smooth panel, turn off **Stamp a groove in the metal** in **Settings**. Or stand the units on feet, as the vintage radio's pieces are (**Radio style** › **Units stand on feet** in the right-click menu, or **Stand the modern radio's units on feet** in **Settings**; off on a new install): each unit is then a piece of its own, in the panel's finish with its own shadow, standing on two feet on the piece below, and the lowest stands on the desk.
  - **Options** at the top of the screen opens a menu where you tick what the radio shows: VU meters, spectrum analyzer, equalizer, world map and the visualizer beside the album art, the **LED backlight**, and **Always on top**. It stays open while you tick, so you can change several at once. It also opens the library. To minimize the radio (or hide it, in widget mode), right-click it and choose **Minimize** (**Hide radio**).
  - The power key turns the radio on and off; its symbol lights up while it plays. Click along the fader's slot to set the volume there, or drag its cap; scrolling over the volume works too.
  - **Mute**: click the fader's cap (without dragging it) to mute the radio. While it's muted, the line on the cap blinks red and hovering over the fader says **Click to unmute**: click anywhere on the fader to unmute, and the volume stays where it was. Dragging the cap or turning the volume up unmutes it too.
  - **Random station**: the key after like (or **R**) plays a station picked at random. It doesn't repeat one until it has played them all. **Right-click** it to choose what it picks from:
    - **Your stations** (the default) or **Every station in the world**: the world map's stations (every station in Radio Browser with a location, about 25,000, kept on this PC and refreshed once a week) and yours. A station from the world that isn't in your library plays like one clicked on the world map: add it, or make it a favorite, to keep it. If the world map hasn't got its stations yet, the first press gets them first, and a note over the key says so.
    - **Countries**: tick one or more, and it picks only from those countries' stations; **Every country** (ticked while none is) picks from all of them. The list shows the countries of the stations it picks from, with how many are from each. Type in **Find a country** to find one quickly. The same ticks apply to your stations and the world's.
    - **Play one now** plays one straight away. Hover over the key for what it picks from.
  - **Preset buttons**: the short keys numbered 1 to 6, joined under the keys, play the station put on them, like a car radio's. To put a station on one, right-click it on the **Favorites**, **Recently played** or **Most played** page, choose **Add to preset button**, and pick a button: it takes the place of the station that was there. The menu shows the station on each button and ticks the ones that hold this station; pick a ticked one to take the station off.
    - **Hold** a button for a moment to put the station that's playing on it. A note over the button says which station went on it. A station put on a button goes in your **Favorites** too, if it isn't there already.
    - **Right-click** a button for a window with your favorites: pick one to put it on the button. The window also shows what's on the button now, and has **Empty it** to take it off, **Open Favorites in the library**, and the check box for the second row of buttons.
    - Hover over a button for its number and the station on it ("1. Classic Vinyl HD"); the right-click window says how to use it. Hover over an empty one for how to put a station on it; its number is dim, and pressing it shows a note on that too. The number of the one playing lights up. The **1** to **6** keys on your keyboard press them too.
    - **Second row**: tick **Show a second row of buttons, 7 to 12** in a button's right-click window, or **Show a second row of preset buttons, 7 to 12, under the first** in **Settings**, for six more buttons under the first row. **Shift+1** to **Shift+6** press them. The volume fader stays centered beside both rows, and the screen grows a row taller to make room, so the song's lines keep theirs.
  - The picture shows the album art, or the station's logo when there's no cover. Hover over it and choose **Visualizer** to show projectM there instead (or press **V**). Hover over the visualizer for the preset's name, on a line of its own along the top, and under it the previous and next preset (**‹** and **›**) and the lock key, which keeps the preset that's showing until you press it again.
  - While the visualizer plays, hover over it and press the widen button (or **Z**) to spread it across the whole radio. Hover there for the song, the visualizer's preset keys, and previous, stop, next and the random key (right-click it to choose what it picks from). Above them are the preset buttons, **1** to **6** (and **7** to **12** when the second row is on), which work like the radio's own: press one to play its station, hold it to put the station playing on it, or right-click it to choose a favorite. On the right are volume down and up, which show the level for a moment, since the fader is hidden under the visualizer. Press the widen button again, or **Esc**, to bring the controls back. When the radio stops, the controls come back by themselves.
  - To keep the album art and put the visualizer where the controls are, hover over the visualizer and press the move-right button, or press **Options** at the top of the screen and tick **Visualizer beside the album art**. It works while the radio plays. To put the visualizer back on the picture, hover over it and press the move-left button; to spread it across the whole radio, press the widen button (or **Z**). Hover over the visualizer for the song, the preset keys, and previous, stop and next. Press its **✕** button, or **Esc**, to bring the controls back. When the radio stops, the controls come back by themselves, and the visualizer returns when it plays again.
  - Click the tuning bar to jump, or scroll over it to step through stations. The band key at the top switches between all stations, favorites, local stations, local weather, My music and your lists.
  - **WX**, to the left of the band key, plays your local weather station: its light comes on and the band key's light goes dark, while the band stays as it was. Press it again, or the band key, to go back to what was playing (if the radio was off before, it turns off again). The **X** key does the same. With **Weather alerts** on, its light takes the alert's color (see **Weather alerts** below).
  - **Panel finish** in **Settings** (or **Panel finish** in the right-click menu) changes what the units sit in: brushed silver, graphite, black, champagne gold, copper, bronze, blue, red or racing-green anodized metal, carbon fiber, the light woods maple, birch, light oak and pine, or the dark woods: the vintage radio's cabinet, walnut, mahogany, rosewood and ebony. **Match the VU meters** goes back to the metal that suits the meters' look. On the vintage radio the finish covers the cabinet too, and its VOLUME and TUNING labels change color to stay readable; with **Match the VU meters** or **Vintage radio cabinet**, the cabinet keeps its own walnut. The woods are polished like the vintage radio's cabinet, with its grain running almost level, and **Vintage radio cabinet** is the cabinet's own wood, grain, polish and rim. **Carbon fiber** is a black 2 x 2 twill weave under a high-gloss clear coat, polished like the vintage radio's cabinet: the fibers' sheen fades softly from corner to corner, under the cabinet's varnish shine along the top and its rim. The keys on the units stay dark whatever the finish.
  - **Text color** in the right-click menu (or in **Settings**) colors the song and station: on the modern radio's screen, and on the vintage radio's dial. **Default** is each radio's own (white on the modern radio, the dial's own printing on the vintage one), **Match the album art** follows the album cover's color, lightened when it's too dark to read, and there are seven ready-made colors. **Pick a color…** opens a color wheel: go around it for the color and toward its middle for paler shades, set the brightness with the slider, or type a color as #RRGGBB. The radio shows each color as you pick it; **Cancel** puts back the one it had. Tick **Keys use the text color too** (in **Settings**: **The keys' symbols and labels use the text color too**) and the symbols and labels on the keys take the same color, on the radio and on its units. On the vintage radio's cream keys, and on its dial while it's lit, they take a deeper shade of it so they stay readable.
  - Double-click the screen, or press **F11**, for the full-screen visualizer.
- **Vintage**: a wooden table radio on two feet. The units you add (map, meters, analyzer, equalizer) each stand on feet like the radio's, so the pieces look stacked one on another.
  - **POWER** plays or stops. **BACK** and **NEXT** step through stations.
  - **Preset buttons**: six small ivory keys in brass frames under the piano keys, numbered 1 to 6, work like the modern radio's (see **Preset buttons** above): each plays the station put on it, hold one to put the station that's playing on it, right-click one to choose from your favorites, and the **1** to **6** keys press them too. With the second row on, keys 7 to 12 go under the first six, and the cabinet grows a little taller to make room for them. The one whose station is playing stays pushed in, with its number in red; an empty one's number is faint.
  - The dial fills the space above the knobs. Its glass has the printed FM and AM scales with the needle, and under them the station and what's playing (the song, or the stream's details), printed in the same style; a song too long to fit scrolls back and forth. The dial lights up while the radio plays, and its printing turns dark brown on the lit glass. Double-click the station or song for the library.
  - Turn or scroll the tuning knob to move the needle; the station starts when the knob stops. Click the scale to jump, or scroll anywhere on the dial. Scroll the volume knob to change volume.
  - **BAND** switches between all stations, favorites, **LOCAL** (the stations near you), **WX** (the local weather stations), **MUSIC** (your own songs) and each of your lists.
  - **WX**, to the left of **BAND**, plays your local weather station and stays down while it plays; the band and the dial stay where they were. Press it again, or **BAND**, to go back to what was playing (if the radio was off before, it turns off again). The **X** key does the same. A small pilot bulb sits above it (above **BAND** when the WX key is hidden), lit while there's a weather alert.
  - **MENU**, the small ivory key above the right end of the keys (over **LIKE**, level with the bulb), opens a menu: keep the radio on top of other windows, the VU meters, spectrum analyzer, equalizer and world map, opening the library, and hiding the radio. Everything else is in the right-click menu.
- **Animation** in **Settings** sets how often the meters, analyzer, equalizer and backlight move: **Smooth** (30 frames a second), **Lighter** (20) or **Lightest** (15). While the radio plays, most of what it costs the computer is redrawing its see-through window, so fewer frames use less: on a test PC the radio with its map, meters, analyzer and equalizer took about 19% of one processor core at 30 frames, 15% at 20 and 12% at 15. The needles and lights keep their speed at any setting.
- Drag either radio to move it. Right-click it for its menu, in three parts:
  - What's playing: play or stop, the band, **Weather** (the weather band and weather alerts), favorite, like the song, a different cover or one found by name, recording, the sleep timer and the sound (where it plays, leveling and the equalizer per station).
  - **On the radio**: the screen, world map, VU meters, spectrum analyzer, equalizer and visualizer. Each shows whether it's on, and its submenu has its look and its settings. To move a unit above or below the radio, drag it by its grip.
  - **Look**: the radio style, panel finish, text color, backlight and size. Below that are always on top, static when tuning and widget mode, then opening the library, minimizing (or hiding) the radio and exiting.
  - Like the app's other menus, a submenu shows what it's set to in gray, a check marks a setting that's on, a dot marks the option chosen, and shortcut keys are listed on the right.

**Backlight.** An LED strip on the back of the radio that lights up the wall around it. Press **L** on the radio to turn it on or off, or tick **LED backlight** in **Options** on the modern radio. Right-click the radio and choose **Backlight** for its effect, colors, brightness and speed; there's more in **Settings**.
- The light follows the radio's outline and every unit on it. On the vintage radio it lights only the outside of the stack, not the gaps between the pieces. It's brightest just past the edge, with a soft shadow where the radio meets it. Clicks go straight through it to whatever is behind.
- Effects: steady, breathe, fade between colors, color wave, rainbow, chase, twinkle, candle flicker and heartbeat. Three follow the music: flash on the beat (with the next color on each beat), pulse with the music, and spectrum (bass at the bottom, treble at the top). They listen only to this app's sound, and glow softly while the radio is stopped.
- Colors: pick one, or several to mix (in **Settings**, click the colors; the numbers show their order around the radio). There are ready-made sets such as Synthwave, Sunset, Ocean and Party, or the light can take its colors from the album art.
- Brightness goes from dim to bright, the speed from slow to fast, and the glow comes in three sizes.

**VU meters.** A pair of analog VU meters that sit with the radio. Turn them on with **Options** on the modern radio (**MENU** on the vintage one), the **M** key, the right-click menu or **Settings**.
- On the modern radio they share its panel, above or below the radio, wherever you drag them. On the vintage radio they sit on their own plate.
- The needles show left and right, or bass and treble. Click **MODE** on the meters, or press **T**, to switch.
- Looks: Emerald, Vintage amber, Ruby, Synthwave, Silver emerald, Silver ruby, Classic, and Album colors (the lamps take the cover's color).
- Point at the meters and two keys appear in the right meter's top corner: **Inside** (see **Inside the meters** below) and **Colors**. While the spectrum analyzer is on, a **Stack** key shows in the left meter's top corner too (see **Together with the VU meters** under **Spectrum analyzer**). **Colors** opens a strip of colors like the analyzer's, but along the top of the meters, over the scales, so the faces and domes stay in view. It has three tabs:
  - **Lamps**: the look's own, **Album** (the cover's color, changing with each song), nine ready-made colors (Green, Lime, Amber, Red, Pink, Violet, Blue, Ice blue and Warm white) and a color wheel.
  - **Faces**: the look's own, **Album** (a deep shade of the cover's color), nine ready-made colors (Black, Graphite, Navy, Teal, Forest, Plum, Wine, Cream and White) and a color wheel. Light faces get dark markings, dark faces light ones.
  - **Domes**: the glowing half circles at the bottom of the meters, over the needles. They're lit like the lamps unless you choose **Album**, one of the lamps' nine colors or one from a color wheel.
  - Each swatch is a little lit meter. Point at one and the meters show it; click it to keep it. The wheel shows its color on the meters as you pick. Each look keeps its own lamp, face and dome colors.
  - They're also under **Lamp color**, **Face color** and **Dome color** in the VU meters' right-click submenu, and in **Settings**. Album colors takes its lamps from the cover, so it only has the **Faces** and **Domes** tabs.
- The domes can be turned off: untick **Show the domes** in the VU meters' right-click submenu, or **Show the glowing domes at the bottom of the meters** in **Settings**. The needles then rise from the bottom edge of the faces, as on a meter whose pivots sit below its window, and the **Colors** strip has no **Domes** tab. The switch covers the meters on both radios; the domes are on in a new install.
- **Inside the meters**, in the VU meters' right-click submenu or in **Settings**, plays something behind the scales and needles: **The visualizer**, one picture seen through both faces while the radio plays, or **The spectrum analyzer**, an analyzer in each meter in the analyzer's look, pattern and colors (whether or not the analyzer is shown on its own). **Opacity** sets how strongly it shows, from faint to covering the faces: 20% to 100% in the menu, 10% to 100% on the slider in **Settings**. It's **Nothing** in a new install.
  - Or point at the meters and press **Inside**, beside **Colors**: a strip along the top of the meters, like the colors strip, has **Nothing**, **Visualizer** and **Analyzer**, then **Opacity** with **−** and **+** keys (10% a press) and the percentage. Scrolling over the strip changes the opacity 5% at a time. The opacity keys are grayed out while it's **Nothing**. Press **×**, or move the pointer away, to close it.
- The meters allow for the volume setting, so turning the radio down doesn't drop the needles. The red PEAK light flashes on loud peaks.

**Spectrum analyzer.** Shows what's playing split into frequency bands, from deep bass to 16 kHz. Turn it on with **Options** on the modern radio (**MENU** on the vintage one), the **S** key, the right-click menu or **Settings**.
- It sits on the radio's panel like the VU meters, above or below the radio, and fills the panel's width. If both are on, the analyzer goes nearer the radio, until you drag the pieces into another order.
- **Together with the VU meters**: with both on, the meters and the analyzer can share one piece instead of two. Choose how under **With the spectrum analyzer** in the VU meters' right-click submenu (or **With the VU meters** in the analyzer's), or **With the analyzer** in **Settings**: **Meters, then the analyzer**, **The analyzer, then the meters**, **The analyzer between the meters**, **Meters stacked, then the analyzer**, or **The analyzer, then meters stacked**. Side by side, the meters give up the column with their **MODE** button and the analyzer takes a meter's size, so the piece is three windows of one size in a row, filling the panel's width. It's shorter than the two pieces were, and sits where the meters' piece does. **MODE** becomes a **Mode** key in the left meter's top corner, shown while you point anywhere at the piece, the analyzer too (**T** still switches). Each part keeps its own keys, and the analyzer's **Colors** strip, like the meters' **Colors** and **Inside** strips, runs along the whole piece. The analyzer can't be made taller here.
  - **Stacked**: the meters stand one on the other at half height in a narrow column at one end, and the analyzer stretches across the rest of the piece. The meters' keys shrink to their symbols (hover over one for its name).
  - **The Stack key**: point at the meters and press **Stack**, in the left meter's top corner (beside **Mode** when they share the piece), to stack them beside the analyzer on the side they're on. Meters on a piece of their own move onto the analyzer's piece, stacked at its left. Stacked, the key shows two meters side by side: press it to put them side by side again. It shows while the analyzer is on.
  - **Make stacked meters bigger**: point at them and a grab bar (a pill with two lines) shows beside their grip, on their top edge. Drag it up and the meters grow, up to twice their height, the analyzer grows just as tall beside them and gets narrower to make room; drag it down to make them smaller again, or double-click it for the smallest size. The piece's bottom edge stays where it is on screen and the radio moves up as it grows, as with the analyzer's own grab bar. The size is kept, and stacking the meters again goes back to it.
  - **Drag the parts**: point at the piece and a small grip of six dots shows on top of each part (on each meter, when the analyzer is between them). Drag it left or right: the part lifts off and follows the pointer, and the other moves aside as it passes. Let go and it settles where it's nearest, and the choice in the menus and **Settings** changes with it. Side by side, the analyzer can go to the left, the middle or the right; stacked, the meters go to either end. **Apart, each on its own piece** (as in a new install) puts them back.
- **Make it taller**: point at the analyzer and a grab bar shows in the middle of its top edge. Drag it up to make the analyzer taller, up to twice its usual height, or down to make it shorter again. Double-click it for the usual height. The analyzer's bottom edge stays where it is and the radio moves up as it grows (as far as the top of the screen). The segmented looks get more segments, not bigger ones. The height is kept.
- Point at the display and a **Pattern** and a **Look** button appear in its top corners; each moves on to the next one. Clicking the display's left or right half does the same, and so do the **P** (pattern) and **A** (look) keys. The new name shows for a moment.
- **Colors**, beside **Look**, opens a strip of colors along the bottom of the display, with two tabs:
  - **Bars**: the look's own, **Album** (the cover's color, changing with each song), nine ready-made sets (Fire, Ice, Sunset, Ocean, Rainbow, Neon, Green, Gold and White) and a color wheel. The wheel sets the bottom of the bars, their top and the peaks, one at a time. Crystal stacks keeps chosen colors instead of changing them every 20 seconds.
  - **Background**: the look's own, **Album** (a deep shade of the cover's color), nine ready-made colors (Black, Graphite, Slate, Navy, Teal, Forest, Plum, Wine and Espresso) and a color wheel. Each swatch shows the bars on it. On the waterfall, it's the color of the quiet parts; on the neon skyline, the sky.
  - Point at a swatch and the display shows it; click it to keep it. The wheel shows its colors on the analyzer as you pick. Each look keeps its own bar colors and background.
  - They're also under **Bar colors** and **Background** in the analyzer's right-click submenu, and in **Settings**. Album colors takes its bars' colors from the cover, so it only has the **Background** tab.
- Twelve looks:
  - Hi-fi LED: green, yellow and red segments.
  - Rainbow: glossy segments with a reflection.
  - Arcade: blocks colored by height.
  - Fine lines: a dense comb of glowing lines.
  - Mountain: a smooth filled outline.
  - Acrylic: stacked glowing slabs.
  - Crystal stacks: towers of clear plates lit from the middle, with a floating peak plate. The colors change every 20 seconds while music plays.
  - LED matrix: a black board of tiny LEDs, blue, then green, then red at the top.
  - Fluorescent display: an 80s hi-fi display with frequency labels.
  - Waterfall: a scrolling history in color.
  - Neon skyline: a synthwave horizon.
  - Album colors: rounded bars in the cover's color.
- Four patterns, which change how the sound is laid out:
  - Bass to treble.
  - Bass in the middle, mirrored out to the treble on both sides.
  - Stereo, side by side: left channel on the left, right on the right.
  - Stereo, up and down: left channel above the line, right channel below.
- Peaks are held for a moment and then drop. Like the meters, it allows for the volume setting.

**Equalizer.** A 10-band graphic equalizer in the style of a rack EQ, with one fader per octave from 31 Hz to 16 kHz. Turn it on with **Options** on the modern radio (**MENU** on the vintage one), the **E** key, the right-click menu or **Settings**.
- It sits on the radio's panel like the VU meters, below the radio by default. If several units are on, the equalizer goes nearest the radio, until you drag the pieces into another order.
- Drag a fader up or down, scroll over it, or double-click it to put it back to 0 dB. Moving a fader switches the equalizer in.
- **LEVEL** sets the output level from −12 to +6 dB: drag up or down, scroll, or double-click for 0 dB.
- **IN / OUT** (or the **I** key) switches the equalizer in or takes it out completely; the green light shows when it's in.
- **LOW CUT** takes away rumble and boom below 75 Hz.
- **FBQ** lights the faders by how loud each band is, so the busiest bands stand out. **RANGE** switches the faders between ±12 dB and ±6 dB for finer changes.
- **PRESET** (or the **Q** key) steps through LibVLC's presets (Classical, Club, Dance, Rock and others). **FLAT** puts every fader and the level back to 0 dB.
- The LED meter shows the level coming out of the equalizer, with the volume setting allowed for. **CLIP** lights when a boost pushes the sound past full scale; turn **LEVEL** down if it lights often.
- The **Equalizer** setting in **Settings** switches the same equalizer off, to your own faders, or to a preset.
- **Each station keeps its own equalizer** (in **Settings**, or in the equalizer's submenu on the radio's right-click menu): change the equalizer while a station plays and that station keeps it, for example less bass on a talk station and more on a dance one. Stations you haven't changed use the standard equalizer, and the songs in My music share one. The same submenu puts a station back on the standard equalizer, or makes the one you hear the standard.

**World map unit.** The world map, on the radio's panel. Turn it on with **Options** on the modern radio (**MENU** on the vintage one), the **W** key, the right-click menu or **Settings**.
- It sits on the radio's panel like the VU meters, above the radio by default. On the vintage radio it has its own plate.
- It works like the **World map** page: scroll to zoom in and see more stations, drag to move, hover over a dot to see what's on and click it to play.
- The map runs right across the unit. Hover over it and a column of bold symbols fades in along its right edge (hover over one for its name): **+** and **−** zoom in and out, the **globe** shows the whole world, the **person** shows your stations and the **dots** every station with a location, and the **key** symbol opens the map's key. The one showing (your stations or every station) is in the accent color, and so is the key symbol while the key is open. The symbols fade away when the pointer leaves the map.
- The **key** symbol opens the key just below the map: what each kind of dot means, and how many stations you've clicked and haven't yet, with the percentages. When the screen has no room there, it opens beside the radio instead. It moves with the radio, and the key symbol is in the accent color while it's open. It stays open (even after the app restarts) until you press the key symbol again or the key's **×**. **Show the key** in the **World map** submenu of the right-click menu does the same.
- To make the key bigger or smaller, drag the grip at its bottom right corner, or hold **Ctrl** and scroll over it. It keeps that size.
- Dots you click here are marked just as on the **World map** page, and share the same marks. The **World map** submenu's **Clicked dots** section turns marking on or off, picks a line through the dot or a violet dot, and clears all the marks.
- Drag the plate around the map to move the radio, as with the other units.

**Album art.** When a station announces "Artist - Title", the app looks up the cover and shows it on the modern radio, in the main window's player bar and in the full-screen visualizer.
- Some stations send the title first ("Title - Artist"), or "Title by Artist". When a cover turns up only by reading the station that way, the app reads that station's songs that way from then on, so the song and artist show the right way round too.
- To find covers, the app sends the artist and title (nothing else) to Apple's iTunes Search. If iTunes finds nothing, it asks Deezer.
- Covers are saved on this PC, so each song is looked up only once.
- Don't like the cover? Hover over it and press the circling-arrows button (or press **C** on the radio, or right-click the cover in the player bar and choose **Find a different cover**). Each press shows the next cover found for the song: other releases of it, then the artist's other albums. After the last one comes the station's logo (or, for your own songs, the file's own cover), then the first again. The radio shows which cover it is, such as "Cover 2 of 6 · album name". The app remembers the cover you settle on for that song.
- Missing or wrong cover, or the station doesn't say what's playing? Hover over the picture and click the question mark: in the middle of the radio's picture, and on the player bar's cover in the middle when there's no cover, or in the corner when there is one (or right-click the cover and choose **Search by name…**; on the radio, **Search for the cover by name…**). Type the band and the song title (either one is enough), search, and pick a cover from what iTunes and Deezer have. Only the names you type are sent.
  - The radio and the player bar then show the names you typed, with the album and year.
  - When the station names the song, the app remembers your pick (and your names) for the next time it plays. When it doesn't, the cover stays until the station sends something new, you change stations, or the song has had time to end.
- To turn it off, clear **Look up album art** in **Settings**. The station's logo is shown instead.

**Visualizer.** [projectM](https://github.com/projectM-visualizer/projectm), the open-source Milkdrop visualizer, draws pictures that move with the music.
- It comes with the "Cream of the Crop" pack of nearly 9,800 presets. Presets change every 20 seconds by default.
- Settings let you change how often presets change, limit them to one style (Dancer, Fractal, Geometric, Waveform and others), or run at 30 frames a second to save power.
- It listens only to this app's audio, not other programs. On Windows 10 before version 2004 it falls back to everything your speakers play.
- Full screen: **←**/**→** change preset, **L** keeps the current one, **Space** plays or stops, **↑**/**↓** change volume, **Esc** or a double-click closes. The controls hide after a few seconds.
- Add your own `.milk` presets with **Open presets folder** in Settings.
- The visualizer runs only while it's on screen and something is playing, and it shuts down when not in use.

**Export.** Saves everything in one zip file, and brings it back. It's in the **Export** section of **Settings**.
- **Export everything…** saves everything the app keeps: your settings (with each page's sort, column order and hidden columns, and **Start with Windows**), stations and lists, favorites, song history and the stations you've played that aren't in your library, My music and liked songs (with their covers), song and station ratings, local stations and weather, the covers you chose, recording schedules and your own visualizer presets, and the stations you've clicked on the world map (with how the map marks them, and whether the map's key is open and its size). Your song files and recordings aren't in it; they stay where they are. Station logos and album art aren't either: they come back by themselves. The file includes the area you set for local stations and weather.
- **Import an export…** shows when the export was made and asks before it replaces anything. Ready Radio then restarts with the exported settings and lists. What you had before is kept in the data folder, in a **Before import** folder named with the date and time, so nothing is lost. An export can go to another PC this way too.
- **Export automatically** saves an export on a schedule: every day, week or month, to a folder you choose (`Documents\Ready Radio exports` at first; a backup drive or a synced folder such as OneDrive works well). The first one is made as soon as you turn it on. **Keep** chooses how many to keep, the newest 5, 10 or 30, or all of them; older ones are removed, and only files the app named (`Ready Radio export <date> <time>.zip`) are touched. **Export now** makes one straight away, and **Open the folder** opens it.
- The app needs to be running for a scheduled export, but it can sit in the notification area. If one was due while it was closed, it's made a couple of minutes after the app starts. Below the settings it says when the last export was made and when the next is due. If an export fails, for example because the folder's drive isn't connected, it says why there, and a notification tells you once.

**Extras.**
- Record a station to a file, now or at a set time (see **Scheduled recordings** above).
- Sleep timer with fade-out.
- Wake-up alarm with fade-in.
- Tray icon with song notifications. Click it to open the radio (the library in widget mode); its menu shows or hides the radio.
- Start with Windows.
- Light, dark or system theme. The app's messages and questions follow it too.
- 12-hour (4:30 PM, the default) or 24-hour (16:30) times, under **Settings → General → Time format**. Song history, Liked songs, recordings, the alarm, scheduled recordings and weather alerts all follow it; in 12-hour times the alarm and recording times get an AM/PM box. CSV exports keep 24-hour times so spreadsheets read them.
- **Draw the app on** the graphics card (the default) or the processor, under **Settings → General**. The graphics card draws the radio's glass, shadows, glow and moving meters smoothly and lightly; choose **Processor only** if the app's windows flicker, go black or look garbled on your PC, which a graphics driver can cause. The change takes effect when the app restarts: **Restart now** closes it and opens it again, back on Settings and still playing what was playing. The visualizer always uses the graphics card. When Windows can't give the app a graphics card (over Remote Desktop, for one), it's drawn on the processor anyway, and Settings says so. On a PC with two graphics cards, **Windows graphics settings** opens the page in Windows Settings where you choose which one the app uses.
- A hidden extra on the modern radio. Click the bare metal on each side of the radio (not the units above or below it) ten times, in any order, without stopping for more than a few seconds. The radio turns around to show its back: a back cover for each unit on the panel, and on the radio itself vents, speaker terminals, a rating label, an AC socket and a battery compartment. An LED strip runs around the edge of the back; with the backlight on, its LEDs show the same colors and effect as the glow on the wall, and they go dark with everything else when a battery comes out.
  - Click the battery cover twice: the first click releases the latches, the second opens it. Inside are six worn D cells. Click each one to put in a new one.
  - The music stops when the first old cell comes out. When all six are new, the cover closes, the radio turns back around, and it plays again if it was playing before.
  - Press **Esc** or right-click the back and choose **Turn the radio back around** to stop at any time.

Keyboard shortcuts are listed in **Settings**. The keys the radio draws itself (**MODE** on the VU meters, **Look** and **Pattern** on the analyzer, and the equalizer's keys) are also there for screen readers and other accessibility tools, which can read and press them; the equalizer's faders and **LEVEL** knob show up as sliders, in dB, that they can read and set. Each unit shows up as a group named for it.

## Where things are kept

| What | Where |
|---|---|
| Library and settings | `%APPDATA%\InternetRadio` (`library.json`, `settings.json`, `weather.json`, `app.log`) |
| My music (the folders and files you added, and their tags) | `%APPDATA%\InternetRadio\music.json` |
| Covers you picked with **Find a different cover** or found by name | `%APPDATA%\InternetRadio\covers.json` |
| Stations that name their songs title first, or "Title by Artist" | `%APPDATA%\InternetRadio\song-order.json` |
| Liked songs | `%APPDATA%\InternetRadio\liked.json`, with their covers in `%APPDATA%\InternetRadio\Liked covers` |
| Song ratings | `%APPDATA%\InternetRadio\ratings.json` |
| Station ratings | `%APPDATA%\InternetRadio\station-ratings.json` |
| Local stations | `%APPDATA%\InternetRadio\local.json` |
| Stations clicked on the world map | `%APPDATA%\InternetRadio\map-marks.json` |
| Station logo and album art cache | `%LOCALAPPDATA%\InternetRadio\Cache` (album art in `Cache\art`, up to 400 covers) |
| World map station list | `%LOCALAPPDATA%\InternetRadio\Cache\map-stations.json.gz` (about 2.5 MB, refreshed weekly) |
| A downloaded update, waiting to install | `%LOCALAPPDATA%\InternetRadio\Updates` (removed once it's in) |
| Your own visualizer presets | `%APPDATA%\InternetRadio\Presets` |
| Recordings | `Music\Internet Radio Recordings` (can be changed) |
| Scheduled exports | `Documents\Ready Radio exports` (can be changed) |
| What you had before an import | `%APPDATA%\InternetRadio\Before import <date> <time>` |

If a station won't play, `app.log` records the audio engine's reason. For example, HTTP 530 means the station's own server is down.

Third-party licenses (projectM and LibVLC are LGPL 2.1) are listed in `THIRD-PARTY-NOTICES.txt`. The world map uses [Natural Earth](https://www.naturalearthdata.com) outlines (public domain).

## Contributors

Made by seenixh, with Claude (Anthropic's AI model, in Claude Code) as co-developer.
