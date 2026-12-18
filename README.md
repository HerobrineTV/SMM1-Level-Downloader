# SMM1-Level-Downloader
A Super Mario Maker 1 Level Downloader designed for the Use of the WayBackMachines Level Collection

![License](https://img.shields.io/github/license/HerobrineTV/SMM1-Level-Downloader)
![Version](https://img.shields.io/github/v/release/HerobrineTV/SMM1-Level-Downloader)
![Contributors](https://img.shields.io/github/contributors/HerobrineTV/SMM1-Level-Downloader)

If u want to support this Project,

[![ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/Q0H726HIOB)

<img width="1180" height="790" alt="Download tab: search by creator name" src="docs/screenshots/download.png" />


# Features:
- Download every existing SMM1 Level from the Archive
- Download Multiple Levels at once
- Have a course Preview for saved Courses
- Have a WildCard Search for Levels (Takes sometimes a bit, but working)
- Use Proxies to download Levels even faster (needs to be enabled in Settings)
- Delete Levels (Currently Downloads only please, else it could break stuff!!!)
- Import Levels from other Archives as long as they are saved the same Way!
- Search by the Official Level IDs through the Database, but make sure u disabled all other searches (except fast search) else it wont work

<img width="1180" height="790" alt="Saved Courses with course details" src="docs/screenshots/saved-courses.png" />

<img width="1180" height="790" alt="User profile" src="docs/screenshots/user-profile.png" />

# Statistics
Now I added some Statistics the Total Searches are tracked since my very First Release.
But the Total Installations and Downloads are newly tracked.

![Total Searches](https://img.shields.io/badge/dynamic/json?label=Total%20Searches&query=%24.TotalLevelSearches&url=https%3A%2F%2Fapi.bobac-analytics.com%2Fsmm1%2Fget%2FTotalLevelSearches)
![Total Installations](https://img.shields.io/badge/dynamic/json?label=Total%20Installations&query=%24.DownloadsSMM1Downloader&url=https%3A%2F%2Fapi.bobac-analytics.com%2Fsmm1%2Fget%2FDownloadsSMM1Downloader)
![Total Level Downloads](https://img.shields.io/badge/dynamic/json?label=Total%20Level%20Downloads&query=%24.TotalDownloads&url=https%3A%2F%2Fapi.bobac-analytics.com%2Fsmm1%2Fget%2FTotalDownloads)
![Total Levels Available](https://img.shields.io/badge/dynamic/json?label=Total%20Levels%20Available&query=%24.TotalLevels&url=https%3A%2F%2Fapi.bobac-analytics.com%2Fsmm1%2Ftotallevels)

# Planned Features
- Level Uploads (maybe idk)
- Accountsystem (maybe idk, but would be needed for the uploads)
- Maybe a Most Downloaded Levels List (Daily/Monthly/Alltime)

# Support
If you want to help with server costs or development progress, you can support the project on Ko-fi:
https://ko-fi.com/herobrinetvv

Support is completely optional and does not unlock extra benefits.

# Usage / Download
Just unzip the release archive and start the SMM1 Level Downloader executable.

# How does this work?
The app gathers the Archive.org download link for the searched level from my database.

Then it is downloading it from Archive.org
(Information here: https://archive.org/details/super_mario_maker_courses_202105)

After that u can View it in Saved Levels in the Programm.
There u will be able to see the Curse display. Which was only possible through Leo's Course Viewer, which he allowed me to implement!
(https://github.com/leomaurodesenv/smm-course-viewer)
Big thanks to him!

Now u can Press the "Open Folder" Button and u will see all your Saved Levels.

Just copy the inside of the folders in your desired Mario Maker 1 Savefile in one of the course files.

# How to get the Testing Levels?
Feel free to download New ones and add them to:
"SMMDownloader\Data\OfficialCourses\OriginalFiles"
And next time u press "Reset Official Courses", it will get loaded if it is a valid File (or if its a broken one it could crash xD)
- https://archive.org/details/smm1-game-dev
- https://archive.org/details/smm1staging

# Can I add more Levels if I only got the File without Definition?
Yes you can, just put it in this Folder: "SMMDownloader\Data\OfficialCourses\OriginalFiles"

# Important Note
U have to create the course Files ingame and not by creating a Folder, else they wont show up!
All Copyright of the Used Images goes to Nintendo

# Credits
- [HerobrineTV](https://github.com/HerobrineTV) - Creator of the App
- [Snoozbuster](https://github.com/snoozbuster) - Course Viewer for the Curse Display
- [LeoMauro](https://github.com/leomaurodesenv) - Course Viewer for the Curse Display
- [ThePalmetto](https://github.com/ThePalmetto) - Improvements to the LevelViewer and Ideas
- [NobleD4](https://github.com/NobleD4) ([MARIO-MAKER-D4TA-EDITOR](https://github.com/NobleD4/MARIO-MAKER-D4TA-EDITOR)) - Improved Level Informations; thumbnail previews and the temporary course cache follow the D4TA Editor's validated preview design (independent reimplementation)
- [SmmServer](https://github.com/SmmServer) (MIT) - the local Super Mario Maker server is a C# port of its server logic
- [NintendoClients](https://github.com/kinnay/NintendoClients) by Kinnay (MIT) - NEX/PRUDP protocol implementation the local server follows (see THIRD-PARTY-NOTICES.md)
- [Real-ESRGAN](https://github.com/xinntao/Real-ESRGAN) by Xintao Wang et al. (BSD-3-Clause) - model used to upscale course thumbnails locally, run with [ONNX Runtime](https://github.com/microsoft/onnxruntime) (MIT)

### Sprite rips
Sprite sheets from [The Spriters Resource](https://www.spriters-resource.com/wii_u/supermariomaker/), used for the Course Viewer and the course style display:
- [Backgrounds (SMB1)](https://www.spriters-resource.com/wii_u/supermariomaker/asset/69716/) - ripped by Random Talking Bush
- [Backgrounds (SMB3)](https://www.spriters-resource.com/wii_u/supermariomaker/asset/69717/) - ripped by Random Talking Bush
- [Backgrounds (SMW)](https://www.spriters-resource.com/wii_u/supermariomaker/asset/69736/) - ripped by Random Talking Bush
- [Course Style Icons](https://www.spriters-resource.com/wii_u/supermariomaker/asset/70841/) - ripped by Hiccup, with NWPlayer123
- [Gamestyle Icons](https://www.spriters-resource.com/wii_u/supermariomaker/asset/608753/) - ripped by tixchris486

Custom Course Viewer sprites by [ThePalmetto](https://github.com/ThePalmetto), from their [smm-course-viewer pull requests](https://github.com/leomaurodesenv/smm-course-viewer/pulls?q=author%3AThePalmetto) (`Assets/CourseViewer/custom`): Shoe Goomba and Stiletto, Spiny and Buzzy Shellmets, Angry Wiggler body, P Switch (SMB1/NSMBU) and the door card symbols. The cannon angles, wing positions and Wiggler layout follow the same pull requests.

### Repo Views:
![Visitor Count](https://profile-counter.glitch.me/HerobrineTV_SMM1/count.svg)


# I want to build this myself!
Feel free to fork this repo and build it yourself!

If u use Windows that is the build command I used:

`dotnet publish AvaloniaApp\SMMDownloader.Avalonia.csproj -c Release -r win-x64 --self-contained true -o publish\windows-x64`

For Linux:

`dotnet publish AvaloniaApp\SMMDownloader.Avalonia.csproj -c Release -r linux-x64 --self-contained true -o publish\linux-x64`

The build is a single executable at the top of the output folder, with the runtime and all libraries packed into it; only the `Assets` folder (the thumbnail upscale model) sits beside it.

To run it, just start the 

SMMDownloader.Avalonia.exe
or
SMMDownloader.Avalonia

and run it on your Machine!
