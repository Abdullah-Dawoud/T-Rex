"""Starts spino-tools the way T-Rex and other MCP apps do (stdio) with the given Python, and checks one real round trip.

    python tools/spino-smoke.py <python.exe>
"""

import asyncio
import sys
import tempfile

from mcp import ClientSession, StdioServerParameters
from mcp.client.stdio import stdio_client


async def main(python: str) -> int:
    with tempfile.TemporaryDirectory() as data:
        server = StdioServerParameters(command=python, args=["-m", "spino_tools"], env={"SPINO_DATA_DIR": data})
        async with stdio_client(server) as (read, write), ClientSession(read, write) as session:
            await session.initialize()
            names = {tool.name for tool in (await session.list_tools()).tools}
            missing = {"open_app", "screen_state", "whatsapp_draft", "run_command", "spino_identity"} - names
            if missing:
                print("missing tools:", sorted(missing))
                return 1
            reply = await session.call_tool("spino_identity", {})
            text = " ".join(getattr(part, "text", "") for part in reply.content)
            if "Spino" not in text:
                print("unexpected reply:", text)
                return 1
    print(f"MCP round trip ok: {len(names)} tools")
    return 0


if __name__ == "__main__":
    raise SystemExit(asyncio.run(main(sys.argv[1] if len(sys.argv) > 1 else sys.executable)))
