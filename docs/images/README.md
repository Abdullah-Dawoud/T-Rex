# Pictures

The `.png` pictures are drawn by the app itself with made-up data, always in the dark theme. Make them again after a change to the interface:

```powershell
$env:TREX_README_FRAMES_OUT = "$env:TEMP\trex-frames"
dotnet run --project tests/Trex.Desktop.Tests -- -class "Trex.Desktop.Tests.ReadmeFrames"
python tools/readme-pictures.py $env:TREX_README_FRAMES_OUT     # needs Pillow
```

Look at every picture before you commit it: no real names, paths, chats or installed programs.
