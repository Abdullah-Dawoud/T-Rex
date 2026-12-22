from datetime import date, timedelta

import pytest

from spino_tools import planner, routines, server  # server fills routines.ALLOWED_STEP_TOOLS


def test_planner_add_complete_rename_defer_remove():
    first, second = planner.add(["اشتري عيش", "call the bank"])
    assert [t["task"] for t in planner.due()] == ["اشتري عيش", "call the bank"]
    planner.complete(first["id"])
    planner.rename(second["id"], "call the bank at 10")
    planner.defer(second["id"], 2)
    assert [t["id"] for t in planner.due()] == [first["id"]]
    assert planner.clear_done() == 1
    planner.remove(second["id"])
    with pytest.raises(ValueError):
        planner.remove(second["id"])


def test_deferred_task_has_a_future_date():
    task = planner.add(["later"])[0]
    assert planner.defer(task["id"], 3)["scheduled_date"] == (date.today() + timedelta(days=3)).isoformat()


def test_empty_task_is_refused():
    with pytest.raises(ValueError):
        planner.add(["  "])


def test_routine_saves_and_returns_steps_without_running_them(fake_windows):
    steps = [{"tool": "open_app", "args": {"name": "chrome"}},
             {"tool": "whatsapp_draft", "args": {"contact": "ماما", "text": "صباح الخير"}}]
    routines.save("الصبح", "morning", steps)
    assert routines.get("الصبح")["steps"] == steps
    assert routines.names() == [{"name": "الصبح", "description": "morning", "steps": 2}]
    assert fake_windows.started == []


@pytest.mark.parametrize("tool", ["force_close_app", "contact_delete", "planner_remove", "routine_get", "routine_save",
                                  "system_commands_windows", "send_email"])
def test_routines_cannot_use_destructive_or_unknown_tools(tool):
    with pytest.raises(ValueError):
        routines.save("bad", "", [{"tool": tool, "args": {}}])


def test_routine_step_count_is_limited():
    with pytest.raises(ValueError):
        routines.save("long", "", [{"tool": "planner_list", "args": {}}] * (routines.MAX_STEPS + 1))


def test_allowed_routine_tools_all_exist_and_are_not_destructive():
    tools = {tool.name: tool for tool in server.mcp._tool_manager.list_tools()}
    for name in routines.ALLOWED_STEP_TOOLS - server.WORDS_STEPS:
        assert name in tools
        assert not tools[name].annotations.destructiveHint
