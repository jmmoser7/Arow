# ScriptParasite Project Folder

## Folder Structure

- **.cursorrules** - At project root, auto-loaded by Cursor agents
- **00_CustomRules/** - User custom rules and component mappings
- **01_Scripts/** - All script files (.cs, .py) synced with Grasshopper components
- **02_Remote/** - Remote Control API helper utilities
- **03_Examples/** - Reference examples for script component patterns

## How It Works

1. Click the red button on any C# or Python script component in Grasshopper
2. The script opens in your configured editor (Cursor, VS Code, etc.)
3. Edits are automatically synced back to Grasshopper in real-time
4. The `.cursorrules` file provides AI agents with context about Grasshopper scripting

## Remote Control

If the ScriptParasite Remote Control component is on the canvas, external tools can
interact with Grasshopper via HTTP API on `http://localhost:8765/`.
