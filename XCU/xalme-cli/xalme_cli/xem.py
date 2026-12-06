"""
XEM (Xoeris Engineering Model)
The knowledge repository for Xalme CLI.
Contains knowledge repositories, coding logic, and utility scripts.
"""

import json
import pickle
import zlib
from pathlib import Path

# The 'magic' key for obfuscation. In a real scenario, this would be
# more complex, but for a CLI tool, this makes the file unreadable.
_XEM_MAGIC = b"XOERIS-ENGINEERING-SYSTEMS"

class XEM:
    """
    XEM acts as a central hub for engineering knowledge and advanced coding logic.
    It manages persistent knowledge bases and provides access to specialized scripts.
    It requires a compiled 'xalme.xem' file to unlock its full potential.
    """

    def __init__(self, data_dir=None):
        if data_dir is None:
            self.data_dir = Path.home() / ".xalme" / "xem"
        else:
            self.data_dir = Path(data_dir)

        self.data_dir.mkdir(parents=True, exist_ok=True)
        self.knowledge_file = self.data_dir / "knowledge.json"

        # Check for bundled xalme.xem first (inside the package),
        # then fall back to the one in the home directory (data_dir).
        bundled = Path(__file__).parent / "xalme.xem"
        if bundled.exists():
            self.compiled_file = bundled
        else:
            self.compiled_file = self.data_dir / "xalme.xem"

        self.scripts_dir = self.data_dir / "scripts"
        self.scripts_dir.mkdir(parents=True, exist_ok=True)

        self.knowledge = {}
        self.is_unlocked = False
        self._load_knowledge()

    def _obfuscate(self, data: bytes) -> bytes:
        """XOR-based obfuscation to make the file unreadable to humans."""
        res = bytearray()
        for i in range(len(data)):
            res.append(data[i] ^ _XEM_MAGIC[i % len(_XEM_MAGIC)])
        return bytes(res)

    def _load_knowledge(self):
        """Load stored knowledge or initialize with defaults if unlocked."""
        # 1. Check for the mandatory compiled activation file
        if not self.compiled_file.exists():
            self.knowledge = {"metadata": {"name": "XEM (Locked)", "version": "0.0.0"}}
            self.is_unlocked = False
            return

        try:
            # 2. Attempt to decrypt and load the compiled file
            raw_data = self.compiled_file.read_bytes()
            decrypted = self._obfuscate(raw_data)
            decompressed = zlib.decompress(decrypted)
            compiled_data = pickle.loads(decompressed)

            # If we got here, we are unlocked
            self.is_unlocked = True

            # 3. Load user-added knowledge from JSON
            if self.knowledge_file.exists():
                try:
                    with open(self.knowledge_file, "r", encoding="utf-8") as f:
                        self.knowledge = json.load(f)
                except Exception:
                    self.knowledge = {}

            # 4. Merge compiled defaults into knowledge
            for k, v in compiled_data.items():
                if k not in self.knowledge or k == "metadata":
                    self.knowledge[k] = v

        except Exception:
            self.knowledge = {"metadata": {"name": "XEM (Corrupt)", "version": "0.0.0"}}
            self.is_unlocked = False

    def compile_knowledge(self, source_dict, output_path=None):
        """
        Dev tool: Encrypt and compress a dictionary into a .xem file.
        This is what creates the 'unreadable' extension.
        """
        data = pickle.dumps(source_dict)
        compressed = zlib.compress(data)
        obfuscated = self._obfuscate(compressed)

        target = Path(output_path) if output_path else self.compiled_file
        target.write_bytes(obfuscated)
        return str(target)

    def _save_knowledge(self):
        """Persist knowledge to disk."""
        with open(self.knowledge_file, "w", encoding="utf-8") as f:
            json.dump(self.knowledge, f, indent=2, ensure_ascii=False)

    def query(self, topic):
        """Search the knowledge base for a topic."""
        # Simple recursive search
        def search(data, key):
            if isinstance(data, dict):
                if key in data: return data[key]
                for v in data.values():
                    res = search(v, key)
                    if res: return res
            return None

        result = search(self.knowledge, topic)
        return result if result else f"No specific knowledge found for '{topic}'."

    def learn(self, key, value):
        """Add new information to XEM."""
        self.knowledge[key] = value
        self._save_knowledge()
        return f"Successfully integrated '{key}' into XEM."

    def list_scripts(self):
        """List all available utility scripts in the XEM repository."""
        scripts = list(self.scripts_dir.glob("*.py"))
        return [s.name for s in scripts]

    def execute_logic(self, name, *args, **kwargs):
        """
        Placeholder for executing complex coding logic patterns.
        This can be extended to implement specific refactoring or analysis engines.
        """
        # Logic implementations could be dynamically loaded or hardcoded here
        if name == "analyze_complexity":
            return "Complexity analysis logic: O(n) estimation active."
        elif name == "check_dependencies":
            return "Dependency mapping logic: Scanning for circular imports."
        return f"Logic pattern '{name}' is not yet registered in XEM."

# Singleton instance to be shared across the application
xem = XEM()

if __name__ == "__main__":
    # Self-test
    print(f"XEM v{xem.knowledge['metadata']['version']} initialized.")
    print("Core Principle:", xem.query("principles")[0])
