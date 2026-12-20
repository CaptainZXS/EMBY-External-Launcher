# UI Reference — Page Inventory

Status key: **Screenshot** = genuine runtime capture in `Screenshots/`; **Source-documented** =
documented from fetched web frontend code/routes/models (no authenticated runtime capture);
**Reference-only/Deferred** = route exists in hosted web app but launcher parity is deferred.

| Page / area | Route(s) | Doc | Evidence status |
| --- | --- | --- | --- |
| Startup welcome | `/startup/welcome.html` | `../Pages/Startup/Welcome.md` | Screenshot + source-documented + runtime DOM |
| Startup welcome settings | `/startup/welcome_settings.html` | `../Pages/Startup/README.md` | Source-documented |
| Server selection | `/startup/selectserver.html` | `../Pages/Startup/Server-Selection.md` | Source-documented + runtime auto-selection observed |
| Manual server | `/startup/manualserver.html` | `../Pages/Startup/Server-Selection.md` | Source-documented |
| Sign-in | `/startup/manuallogin.html`, `/startup/login.html` | `../Pages/Startup/Sign-In.md` | Source-documented + runtime DOM (no screenshot retained) |
| Emby Connect / forgot password | `/startup/connectlogin.html`, `connectsignup.html`, `forgotpassword*.html` | `../Pages/Startup/README.md` | Source-documented (routes only) |
| Home | `/home`, `/home/home.html`, `/home_horiz/home.html` | `../Pages/Home/README.md` | Source-documented |
| Favorites | Home tab; `/favorites` route | `../Pages/Home/README.md` | Source-documented |
| Libraries (generic list) | `/list/list.html` + dynamic library params | `../Pages/Libraries/Library-Overview.md` | Source-documented (controller sizes/routes; list.js not line-by-line) |
| Movies | dynamic view (`CollectionType=movies`) | `../Pages/Libraries/Movies.md` | Source-documented |
| TV shows | `/tv`, dynamic view (`tvshows`) | `../Pages/Libraries/TV-Shows.md` | Source-documented |
| Seasons & episodes | series/details + `/list`/`/item` | `../Pages/Libraries/Seasons-and-Episodes.md` | Source-documented |
| Music | `/music` + `/item` | `../Pages/Libraries/Music.md`, `../Pages/Media-Details/Music-Details.md` | Source-documented |
| Playlists | drawer section/items | `../Pages/Libraries/Playlists.md` | Source-documented |
| Search | `/search` | `../Pages/Search/README.md` | Source-documented (`search.js` fully read) |
| Media details | `/item`, `/item/item.html` | `../Pages/Media-Details/README.md` | Source-documented (`item.js` partially read) |
| Video player / OSD | `/videoosd/videoosd.html` | `../Pages/Playback/Video-Player.md` | Source-documented |
| Audio player / now playing | in-app modules | `../Pages/Playback/Audio-Player.md` | Source-documented (modules partially) |
| Settings center | `/settings` | `../Pages/Settings/Settings-Navigation.md` | Source-documented |
| General (app) / Playback (app) / Keyboard & Remote | `/settings/appgeneral.html`, `appplayback.html`, `keyboard.html` | `../Pages/Settings/General.md`, `Playback.md`, `Keyboard-and-Remote.md` | Source-documented |
| Display / Home Screen / Playback / Subtitles / Profile / Notifications (user) | `/settings/display.html`, `homescreen.html`, `playback.html`, `subtitles.html`, `profile.html`, `notifications.html` | `../Pages/Settings/*.md` | Source-documented |
| mpv audio/video settings | `/mpvplayer/audio.html`, `/mpvplayer/video.html` | `../Pages/Settings/Audio.md`, `../07-Media-Playback-Architecture.md` | Source-documented (HTML/JS read) |
| CEC settings | `/cec/cec.html` | `../Pages/Settings/Advanced.md` | Source-documented (route/controller) |
| Server dashboard / general / users / library / Live TV setup / network / transcoding / database / conversions / scheduled tasks / logs / devices / plugins / API keys / premiere / metadata manager | admin routes listed in `../Pages/Server-Administration/README.md` | `../Pages/Server-Administration/README.md`, `../Pages/Settings/Advanced.md` | Source-documented (routes/labels; controllers mostly not read line-by-line) |
| Live TV guide/channels/recordings | `/livetv` + dynamic guide/recorded routes | `../Pages/Live-TV/README.md` | Route/API-level only |
| Startup server wizard (server) | `/wizard/*` | `../Pages/Server-Administration/README.md` | Reference-only (server setup, out of client scope) |
| Plugin pages / configuration pages | `/configurationpage`, `/pluginview`, plugin routes | `../Pages/Settings/Advanced.md` | Route-level only |
| Client logs | `/applogs`, `/applog` | `../Pages/Settings/Advanced.md` | Route-level |
| Downloads / Camera Upload | `/settings/download`, `/settings/cameraupload.html`, `/devices/cameraupload.html` | `../Pages/Settings/Advanced.md` | Route-level (gated features) |

All 81 static routes captured from local server 4.10.3.0 (`routes.txt`) and 82 from
tv.emby.media 26.0.58 are represented above or in `../03-Application-Navigation.md` §3.
