import pytest

from spino_tools import apps


def test_known_app_in_arabic_opens_the_program(fake_windows):
    assert apps.open_app("كروم")["ok"]
    assert fake_windows.started == ["chrome.exe"]


def test_store_app_opens_through_its_uri(fake_windows):
    assert apps.open_app("واتساب")["via"] == "uri"
    assert fake_windows.started == ["whatsapp:"]


def test_unknown_app_is_found_by_the_platform(fake_windows):
    fake_windows.programs["cursor"] = r"C:\Start Menu\Cursor.lnk"
    assert apps.open_app("Cursor")["ok"]
    assert fake_windows.started == [r"C:\Start Menu\Cursor.lnk"]


def test_missing_app_is_reported_not_guessed(fake_windows):
    result = apps.open_app("nothing-here")
    assert not result["ok"] and fake_windows.started == []


@pytest.mark.parametrize("name", [
    "cmd /c del C:\\", "notepad & calc", "chrome https://x.y", "..\\evil", "C:\\Windows\\system32\\cmd.exe",
    "powershell -enc AAAA", "a|b", "x;y", "'quoted'", "", "a" * 65,
])
def test_paths_arguments_and_shell_characters_are_refused(fake_windows, name):
    with pytest.raises(ValueError):
        apps.open_app(name)
    assert fake_windows.started == []


@pytest.mark.parametrize("target", ["C:\\tools\\run.bat", "C:\\x\\setup.msi", "C:\\x\\a.ps1", "C:\\x\\a.vbs"])
def test_scripts_and_installers_are_never_started(fake_windows, target):
    fake_windows.programs["thing"] = target
    assert not apps.open_app("thing")["ok"]
    assert fake_windows.started == []


def test_folders_are_limited_to_the_known_ones(fake_windows):
    assert apps.open_folder("الديسكتوب")["ok"]
    assert fake_windows.started[-1].replace("\\", "/").endswith("someone/Desktop")
    assert not apps.open_folder("windows")["ok"]


@pytest.mark.parametrize("url", ["javascript:alert(1)", "file:///C:/Windows", "ftp://x.y", "https://", "notaurl",
                                 "https://a.b/\nnext"])
def test_only_http_and_https_pages_open(fake_windows, url):
    assert not apps.open_url(url)["ok"]
    assert fake_windows.started == []


def test_https_page_opens(fake_windows):
    assert apps.open_url("https://example.com/a?b=c")["ok"]


def test_close_is_graceful_unless_forced(fake_windows):
    fake_windows.processes["chrome"] = ["chrome.exe"]
    assert apps.close_app("كروم")["closed"] == ["chrome.exe"]
    assert apps.close_app("chrome", force=True)["forced"]
    assert fake_windows.closed == [("chrome.exe", False), ("chrome.exe", True)]


def test_system_processes_are_never_closed(fake_windows):
    fake_windows.processes["explorer"] = ["explorer.exe"]
    result = apps.close_app("explorer", force=True)
    assert not result["ok"] and result["refused_system_processes"] == ["explorer.exe"]
    assert fake_windows.closed == []


def test_closing_a_uri_app_uses_its_process_name(fake_windows):
    fake_windows.processes["whatsapp"] = ["whatsapp.exe"]
    assert apps.close_app("واتساب")["closed"] == ["whatsapp.exe"]


def test_other_systems_say_windows_only(monkeypatch):
    monkeypatch.setattr(apps, "platform", None)
    with pytest.raises(RuntimeError):
        apps.open_app("chrome")
