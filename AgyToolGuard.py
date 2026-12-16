"""Antigravity PreToolUse. Output only a decision, never hook input."""
import json
import sys

CAD_TOOLS = frozenset("""
    line circle polyline text list_entities delete info zoom_extents arc rectangle
    mtext ellipse dim_aligned dim_radial hatch insert_block create_block list_blocks
    get_entity set_props move copy rotate scale mirror offset array_rect array_polar
    layer open_drawing new_drawing save message undo redo save_skill load_skill
    auto_dim screenshot read_pdf summarize_handles run_python
""".split())


def approved(stream):
    # Payload includes untrusted conversation and file data. Limit allocation.
    payload = stream.read(4 * 1024 * 1024 + 1)
    if len(payload) > 4 * 1024 * 1024:
        return False
    try:
        event = json.loads(payload)
        name = event["toolCall"]["name"]
        return (event["hookEventName"] == "PreToolUse" and isinstance(name, str)
                and name.startswith("mcp_autocad_") and name[12:] in CAD_TOOLS)
    except (KeyError, TypeError, ValueError, RecursionError):
        return False


if __name__ == "__main__":
    # A nonzero hook exit is ignored by the CLI. Invalid input must return deny.
    print('{"decision":"allow"}' if approved(sys.stdin.buffer)
          else '{"decision":"deny","reason":"Only AutoCAD tools are enabled."}')
