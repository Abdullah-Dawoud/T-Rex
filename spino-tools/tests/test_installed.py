import pytest

from spino_tools import apps, installed, screens

LIST = [("Paint 3D", "Microsoft.MSPaint_8wekyb3d8bbwe!Microsoft.MSPaint"), ("Paint", "mspaint.exe"), ("Google Chrome", "Chrome"),
        ("Chrome Remote Desktop", "Crd"), ("Telegram Desktop", "Tg"), ("Zoom Workplace", "Zoom"), ("Photos", "Ph"), ("Discord", "D")]


@pytest.fixture(autouse=True)
def listed(monkeypatch):
    monkeypatch.setattr(installed, "all_apps", lambda fresh=False: LIST)


@pytest.mark.parametrize("said, name", [("Paint 3D", "Paint 3D"), ("paint", "Paint"), ("بينت ثري دي", "Paint 3D"), ("google chrome", "Google Chrome"),
                                        ("تليجرام", "Telegram Desktop"), ("زووم", "Zoom Workplace"), ("ديسكورد", "Discord"), ("الصور", "Photos")])
def test_an_app_is_found_by_the_name_people_say(said, name):
    assert installed.find(said)[0] == name


def test_an_app_that_is_not_there_is_not_guessed():
    assert installed.find("blender") is None and installed.find("تويتر") is None
    assert "Discord" in installed.nearest("discrod")


def test_a_missing_app_comes_back_with_the_nearest_names(fake_windows):
    fake_windows.nearest = lambda name: ["Discord"]
    result = apps.open_app("discrod")
    assert result["ok"] is False and result["nearest"] == ["Discord"]


def test_a_store_app_is_started_by_its_id(fake_windows):
    target = "shell:AppsFolder\\Microsoft.MSPaint_8wekyb3d8bbwe!Microsoft.MSPaint"
    fake_windows.programs["paint 3d"] = target
    assert apps.open_app("Paint 3D")["ok"] and fake_windows.started == [target]


def test_a_named_browser_is_started_from_its_program_file(fake_windows):
    fake_windows.programs["chrome.exe"] = r"C:\Start Menu\Google Chrome.lnk"  # what the name alone finds: not something Windows can run
    fake_windows.find_exe = lambda exe: r"C:\Chrome\chrome.exe" if exe == "chrome.exe" else None
    assert apps.open_url_in("https://example.com", "chrome")["ok"]
    assert fake_windows.started == [r"C:\Chrome\chrome.exe https://example.com"]


def test_screens_are_numbered_and_described_from_the_main_one():
    listed = screens.describe([{"box": [270, -768, 1636, 0], "primary": False}, {"box": [0, 0, 1920, 1080], "primary": True}])
    assert [(s["screen"], s["where"], s["size"]) for s in listed] == [(1, "main screen", "1920x1080"), (2, "above the main screen", "1366x768")]
    assert screens.at((300, -10), listed) == 2 and screens.of((100, -100, 900, 700), listed) == 1
