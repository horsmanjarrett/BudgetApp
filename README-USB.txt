BUDGET APP
==========

Nothing needs to be installed. Copy the file for your computer from the USB stick to your computer
(e.g. into Documents) and run it from there.

  Windows ............................ BudgetApp-Windows.exe
  Mac with an M1/M2/M3/M4 chip ....... BudgetApp-Mac-AppleSilicon
  Older Mac with an Intel chip ....... BudgetApp-Mac-Intel
  (Not sure which Mac? Apple menu > About This Mac: "Chip: Apple M..." means Apple Silicon.)


WINDOWS
-------
Double-click BudgetApp-Windows.exe. If Windows says "Windows protected your PC", click
"More info" then "Run anyway" (this only happens because the app isn't from the Microsoft Store).

A black window opens and your browser opens the app at http://localhost:5193.
The first time, it asks you to create a user and password.
Keep the black window open while you use the app; close it to stop the app.


MAC
---
The first time only, open Terminal (Applications > Utilities > Terminal) and run these three lines,
replacing the path with where you copied the file (you can drag the file into the Terminal window
to type its path). They make the file runnable, clear the "downloaded from elsewhere" flag, and
sign it for this Mac (macOS refuses unsigned programs; nothing needs installing for this):

    chmod +x ~/Documents/BudgetApp-Mac-AppleSilicon
    xattr -c ~/Documents/BudgetApp-Mac-AppleSilicon
    codesign --force --sign - ~/Documents/BudgetApp-Mac-AppleSilicon

After that, double-click the file in Finder (or right-click > Open the first time if macOS still
asks). A Terminal window opens and your browser opens the app at http://localhost:5193.
Keep the Terminal window open while you use the app; close it to stop the app.


YOUR DATA
---------
Everything is saved on your own computer, not on the USB stick:
  Windows:  %LOCALAPPDATA%\BudgetApp       (paste into the File Explorer address bar)
  Mac:      ~/Library/Application Support/BudgetApp
The app also makes automatic backups in a "Backups" folder there (Settings page to change).

To keep the data on the USB stick instead, start the app with:  --DataFolder "E:\BudgetData"
