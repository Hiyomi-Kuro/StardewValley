"""GameObserver: reads real state/capabilities on demand and never from screenshots."""

from .models import Capabilities, GameSnapshot, StateParseError, parse_snapshot


class ObservationError(RuntimeError):
    """The host could not obtain a trustworthy structured observation."""


class GameObserver:
    def __init__(self, control):
        self.control = control
        self.capabilities = None
        self.state_reads = 0
        self.capability_reads = 0
        self.last_error = None

    def load_capabilities(self, refresh=False):
        if self.capabilities is not None and not refresh:
            return self.capabilities
        self.capability_reads += 1
        try:
            raw = self.control.read_capabilities()
            capabilities = Capabilities.from_raw(raw)
        except Exception as exc:  # noqa: BLE001
            self.last_error = str(exc)
            raise ObservationError("could not read/parse capabilities: %s" % exc) from exc
        required = {"get_state", "get_objects", "get_tile", "walk_to", "use_tool", "interact"}
        missing = [name for name in sorted(required) if not capabilities.is_supported(name)]
        if missing:
            raise ObservationError("capabilities missing required read/farm actions: %s" % ", ".join(missing))
        self.capabilities = capabilities
        return capabilities

    def observe(self, inline_state=None):
        """Return a parsed snapshot. Uses result.state inline when explicitly supplied to
        avoid an unnecessary second IPC read; otherwise reads the mod's real state.json."""
        capabilities = self.load_capabilities()
        raw = inline_state
        source = "inline_result_state"
        if raw is None:
            self.state_reads += 1
            source = "state_json"
            try:
                raw = self.control.read_state()
            except Exception as exc:  # noqa: BLE001
                self.last_error = str(exc)
                raise ObservationError("could not read real game state: %s" % exc) from exc
        try:
            snapshot = parse_snapshot(raw)
        except StateParseError as exc:
            self.last_error = str(exc)
            raise ObservationError(str(exc)) from exc
        reported = raw.get("capabilities") if isinstance(raw, dict) else None
        if isinstance(reported, dict) and isinstance(reported.get("supported"), list):
            for action in ("walk_to", "use_tool", "interact", "get_objects", "get_tile"):
                if action in reported["supported"] and not capabilities.is_supported(action):
                    raise ObservationError("state/capabilities mismatch for action %s" % action)
        snapshot.load_errors["source_" + source] = 1
        return snapshot

    def observe_result(self, result, fallback=True):
        inline = result.get("state") if isinstance(result, dict) else None
        if isinstance(inline, dict):
            return self.observe(inline_state=inline)
        if fallback:
            return self.observe()
        return None

