#!/usr/bin/env python3
"""Launcher for the host-side autonomous Stardew Valley agent (see stardew_agent/)."""

import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
if HERE not in sys.path:
    sys.path.insert(0, HERE)

from stardew_agent.cli import main  # noqa: E402

if __name__ == "__main__":
    sys.exit(main())
