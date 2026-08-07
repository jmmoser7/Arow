# Remote Control API Quick Reference

## Setup
1. Add "ScriptParasite Remote Control" component to canvas (Math > Script)
2. Server auto-starts on port 8765

## Common Operations (PowerShell / curl)

```powershell
# Check status
curl http://localhost:8765/status

# List all components
curl http://localhost:8765/components

# Read output
curl http://localhost:8765/component/{guid}/output/0

# Set slider value
curl -X POST http://localhost:8765/component/{guid}/input/0 -d '{"value": 42.5}'

# Trigger solution
curl -X POST http://localhost:8765/solve

# Execute code
curl -X POST http://localhost:8765/eval -d '{"code": "return doc.ObjectCount;"}'
```
