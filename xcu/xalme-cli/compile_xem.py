import argparse
import sys
import zipfile
from datetime import datetime, timezone
from pathlib import Path
import json

# Add the package to path so we can import XEM
sys.path.append(str(Path(__file__).parent))
from xalme_cli.xem import XEM

# The default knowledge to compile into the unreadable .xem file
DEFAULTS = {
    "metadata": {
        "name": "XEM Core",
        "version": "2.2.0",
        "provider": "Xoeris"
    },
    "principles": [
        "KISS: Keep It Simple, Stupid - Avoid unnecessary complexity.",
        "DRY: Don't Repeat Yourself - Every piece of knowledge must have a single representation.",
        "YAGNI: You Ain't Gonna Need It - Don't implement features until they are necessary.",
        "SOLID: S-Single Responsibility, O-Open/Closed, L-Liskov Substitution, I-Interface Segregation, D-Dependency Inversion.",
        "SoC: Separation of Concerns - Divide a program into distinct sections, each addressing a separate concern.",
        "PoLA: Principle of Least Astonishment - Design code to behave in a way that users expect it to.",
        "Composition over Inheritance - Achieve polymorphic behavior by containing instances of other classes.",
        "Encapsulation - Hide the internal state and requiring all interaction through a well-defined interface.",
        "Law of Demeter - A unit should only talk to its immediate friends; avoid chains like a.b().c().d().",
        "Tell, Don't Ask - Prefer telling an object what to do over asking for its state and deciding externally.",
        "Fail Fast - Surface errors as close to their source as possible instead of letting bad state propagate.",
        "Command-Query Separation - A method should either perform an action or return data, not both.",
        "Convention over Configuration - Reduce the number of decisions developers must make by providing sane defaults.",
        "Premature Optimization is the Root of All Evil - Optimize only after profiling shows a real bottleneck.",
        "High Cohesion, Low Coupling - Group related responsibilities together; minimize dependencies between modules.",
        "Boy Scout Rule - Leave the code cleaner than you found it, even with small unrelated improvements.",
        "Postel's Law - Be conservative in what you send, liberal in what you accept.",
        "Rule of Three - Only abstract/generalize after the third duplication, not the first.",
        "Occam's Razor for Code - Prefer the simplest design that could possibly work.",
        "Principle of Least Knowledge - A module should know as little as possible about the internals of others.",
        "Robustness Principle - Systems should handle malformed input gracefully rather than crashing.",
        "Explicit is Better than Implicit - Favor obvious, traceable behavior over 'clever' hidden magic.",
        "Make Illegal States Unrepresentable - Design types so invalid combinations simply cannot be constructed.",
        "Parse, Don't Validate - Convert loosely-typed input into a strongly-typed representation once, at the boundary.",
    ],
    "patterns": {
        "Creational": {
            "Singleton": "Ensure a class has only one instance and provide a global point of access.",
            "Factory Method": "Define an interface for creating an object, but let subclasses decide which class to instantiate.",
            "Abstract Factory": "Provide an interface for creating families of related or dependent objects.",
            "Builder": "Separate the construction of a complex object from its representation.",
            "Prototype": "Create new objects by copying an existing object.",
            "Object Pool": "Reuse a fixed set of expensive-to-create objects rather than allocating and destroying them repeatedly.",
            "Dependency Injection": "Supply an object's dependencies from the outside instead of having it construct them itself."
        },
        "Structural": {
            "Adapter": "Allow incompatible interfaces to work together.",
            "Decorator": "Attach additional responsibilities to an object dynamically.",
            "Facade": "Provide a unified interface to a set of interfaces in a subsystem.",
            "Proxy": "Provide a surrogate or placeholder for another object to control access to it.",
            "Bridge": "Decouple an abstraction from its implementation so the two can vary independently.",
            "Composite": "Compose objects into tree structures and treat individual objects and compositions uniformly.",
            "Flyweight": "Share common state across many fine-grained objects to reduce memory use.",
            "Module": "Group related functions, constants, and types behind a single namespace/interface."
        },
        "Behavioral": {
            "Observer": "Define a one-to-many dependency so that when one object changes state, all dependents are notified.",
            "Strategy": "Define a family of algorithms, encapsulate each one, and make them interchangeable.",
            "Command": "Encapsulate a request as an object, thereby letting you parameterize clients with different requests.",
            "State": "Allow an object to alter its behavior when its internal state changes.",
            "Chain of Responsibility": "Pass requests along a chain of handlers.",
            "Mediator": "Define an object that encapsulates how a set of objects interact.",
            "Template Method": "Define the skeleton of an algorithm in a method, deferring some steps to subclasses.",
            "Iterator": "Provide a way to access elements of a collection sequentially without exposing its structure.",
            "Visitor": "Separate an algorithm from the object structure it operates on by double dispatch.",
            "Memento": "Capture and externalize an object's internal state so it can be restored later without violating encapsulation.",
            "Null Object": "Provide a default do-nothing implementation to avoid null checks scattered through code."
        },
        "Architectural": {
            "MVC": "Model-View-Controller: Separates data logic, UI, and input handling.",
            "MVVM": "Model-View-ViewModel: Facilitates separation of development of the GUI via a markup language or GUI code.",
            "Clean Architecture": "Organize code into concentric layers with a strict dependency rule pointing inwards.",
            "Hexagonal Architecture": "Ports and Adapters - Decouple the core logic from external dependencies.",
            "Microservices": "Architectural style that structures an application as a collection of services.",
            "CQRS": "Command Query Responsibility Segregation - Separate read and write operations.",
            "Event Sourcing": "Persist state as a sequence of events rather than the current snapshot, allowing full replay.",
            "Layered Architecture": "Organize code into horizontal layers (presentation, business, data) each depending only downward.",
            "Pipe and Filter": "Process data through a sequence of independent, composable transformation stages.",
            "Service-Oriented Architecture": "Structure an application as loosely coupled, independently deployable services communicating over a network."
        },
        "Concurrency": {
            "Producer-Consumer": "Decouple work generation from work processing via a shared queue.",
            "Actor Model": "Isolate mutable state inside actors that communicate only via asynchronous messages.",
            "Future/Promise": "Represent the eventual result of an asynchronous operation as a first-class value.",
            "Read-Write Lock": "Allow concurrent reads but exclusive access for writes to shared data.",
            "Thread Pool": "Reuse a bounded set of worker threads instead of spawning a new thread per task."
        },
        "Enterprise Integration": {
            "Message Queue": "Decouple producers and consumers via an intermediary broker for asynchronous communication.",
            "Circuit Breaker": "Stop calling a failing downstream service temporarily to prevent cascading failures.",
            "Saga": "Coordinate a sequence of local transactions across services with compensating actions on failure.",
            "API Gateway": "Provide a single entry point that routes, aggregates, and enforces policy across backend services.",
            "Retry with Backoff": "Retry a failed operation with increasing delay (often exponential + jitter) to avoid overwhelming a recovering system.",
            "Bulkhead": "Isolate resources per component so failure in one doesn't exhaust resources needed by others."
        }
    },
    "algorithms_and_data_structures": {
        "Complexity Basics": {
            "Big O": "Describes the upper bound of an algorithm's growth rate as input size increases; used to compare scalability, not raw speed.",
            "Common Orders": "O(1) constant, O(log n) logarithmic, O(n) linear, O(n log n) linearithmic, O(n^2) quadratic, O(2^n) exponential.",
            "Amortized Analysis": "Average cost per operation over a sequence, even if individual operations occasionally cost more (e.g. dynamic array resizing)."
        },
        "Core Data Structures": {
            "Array": "Contiguous fixed-size memory; O(1) index access, O(n) insert/delete in the middle.",
            "Linked List": "Nodes linked via pointers; O(1) insert/delete at a known position, O(n) access.",
            "Hash Map": "Key-value store with average O(1) lookup/insert via hashing; worst case O(n) on collisions.",
            "Stack": "LIFO structure; push/pop O(1). Used for backtracking, expression parsing, call stacks.",
            "Queue": "FIFO structure; enqueue/dequeue O(1). Used for BFS, task scheduling.",
            "Binary Search Tree": "Ordered tree with O(log n) average search/insert/delete; degrades to O(n) if unbalanced.",
            "Balanced Trees": "AVL and Red-Black trees maintain O(log n) worst-case operations via rotation rules.",
            "Heap": "Complete binary tree maintaining min/max at the root; O(log n) insert/extract, O(1) peek. Backbone of priority queues.",
            "Trie": "Prefix tree for strings; O(k) lookup/insert where k is key length. Used for autocomplete, IP routing.",
            "Graph": "Nodes and edges representing relationships; represented via adjacency list (sparse) or matrix (dense).",
            "Disjoint Set (Union-Find)": "Tracks a partition of elements into disjoint sets; near-O(1) union/find with path compression and union by rank.",
            "Bloom Filter": "Probabilistic set membership structure; no false negatives but allows false positives, O(1) space-efficient lookup.",
            "Skip List": "Layered linked list giving O(log n) search/insert without tree rebalancing.",
            "B-Tree / B+ Tree": "Self-balancing multi-way tree optimized for block storage; backbone of most database indexes."
        },
        "Core Algorithms": {
            "Binary Search": "O(log n) search in a sorted collection by repeatedly halving the search space.",
            "Merge Sort": "O(n log n) stable, divide-and-conquer sort; good for linked lists and external sorting.",
            "Quick Sort": "O(n log n) average, in-place divide-and-conquer sort; O(n^2) worst case on bad pivots.",
            "BFS": "Breadth-first traversal using a queue; finds shortest path in unweighted graphs.",
            "DFS": "Depth-first traversal using a stack/recursion; used for topological sort, cycle detection.",
            "Dijkstra's Algorithm": "O((V+E) log V) shortest path in weighted graphs with non-negative edges, using a priority queue.",
            "Bellman-Ford": "O(VE) shortest path algorithm that tolerates negative edge weights and detects negative cycles.",
            "A* Search": "Informed pathfinding combining Dijkstra with a heuristic estimate to reach the goal faster.",
            "Topological Sort": "Orders nodes of a DAG so every edge points forward; used for build/task dependency resolution.",
            "Kruskal's / Prim's Algorithm": "Greedy algorithms for finding a Minimum Spanning Tree in a weighted graph.",
            "Dynamic Programming": "Solve problems by caching solutions to overlapping subproblems (memoization or tabulation).",
            "Greedy Algorithms": "Make the locally optimal choice at each step; correct only when the problem has optimal substructure and the greedy-choice property.",
            "Two Pointers": "Use two indices moving toward/away from each other to solve array/string problems in O(n).",
            "Sliding Window": "Maintain a moving subrange to solve subarray/substring problems in O(n) instead of O(n^2).",
            "Backtracking": "Explore a search space by trying partial solutions and abandoning ('pruning') ones that can't lead to a valid result.",
            "KMP String Matching": "O(n+m) substring search using a precomputed failure function to avoid re-scanning matched characters.",
            "Union-Find (Kruskal's helper)": "Efficiently tracks connected components while building a spanning tree edge by edge."
        }
    },
    "programming_paradigms": {
        "Functional Programming": {
            "Pure Functions": "Given the same input, always return the same output with no observable side effects.",
            "Immutability": "Data is never mutated in place; transformations produce new values, simplifying reasoning about state.",
            "First-Class Functions": "Functions can be passed as arguments, returned from other functions, and assigned to variables.",
            "Higher-Order Functions": "Functions like map/filter/reduce that take or return other functions.",
            "Referential Transparency": "An expression can be replaced with its value without changing program behavior.",
            "Function Composition": "Build complex behavior by chaining small functions: h(x) = f(g(x)).",
            "Monads": "A pattern for sequencing computations that carry extra context (e.g. Optional/Maybe, Either, Promise)."
        },
        "Object-Oriented Programming": {
            "Polymorphism": "Objects of different types respond to the same interface/message in type-specific ways.",
            "Abstraction": "Expose only essential behavior through an interface, hiding implementation detail.",
            "Interfaces over Implementations": "Program against abstractions/interfaces so concrete implementations can be swapped freely.",
            "Liskov Substitution in Practice": "Subclasses must be usable anywhere their base class is expected without breaking correctness."
        },
        "Reactive Programming": {
            "Streams": "Model data as a sequence of asynchronous events over time that can be transformed with operators.",
            "Backpressure": "A mechanism for a slow consumer to signal a fast producer to slow down, preventing memory overload.",
            "Declarative Data Flow": "Describe what should happen when data changes rather than manually wiring imperative callbacks."
        },
        "Procedural Programming": {
            "Top-Down Design": "Break a problem into a sequence of procedures/functions called in order.",
            "Structured Programming": "Use only sequence, selection, and iteration control structures — avoid unstructured jumps like goto."
        }
    },
    "code_smells_and_refactoring": {
        "Common Code Smells": {
            "Long Method": "A function doing too much; hard to name, test, or understand at a glance.",
            "God Object": "A single class that knows or does far too much, becoming a dumping ground for logic.",
            "Feature Envy": "A method that uses another object's data more than its own — logic probably belongs on that object.",
            "Shotgun Surgery": "A single conceptual change requires editing many unrelated classes/files.",
            "Primitive Obsession": "Overusing raw primitives (strings, ints) instead of small domain types (Money, EmailAddress).",
            "Duplicate Code": "The same logic copy-pasted in multiple places instead of extracted once.",
            "Long Parameter List": "A function with many parameters, signaling it should take an object or be split up.",
            "Speculative Generality": "Abstractions and hooks added for hypothetical future needs that never materialize.",
            "Magic Numbers/Strings": "Unexplained literal values embedded in logic instead of named constants."
        },
        "Refactoring Techniques": {
            "Extract Method": "Pull a fragment of a long method into its own well-named method.",
            "Extract Class": "Split a class doing too much into two classes with clearer responsibilities.",
            "Rename": "Improve a name to reveal intent — one of the highest-value, lowest-risk refactors.",
            "Replace Conditional with Polymorphism": "Convert a type-switch/if-chain into subclasses implementing a common method.",
            "Introduce Parameter Object": "Bundle a long parameter list into a single cohesive object.",
            "Inline Method/Variable": "Remove indirection that no longer adds clarity by inlining a trivial method or variable.",
            "Replace Magic Number with Named Constant": "Give unexplained literals a descriptive name.",
            "Decompose Conditional": "Extract complex boolean conditions and their branches into well-named methods."
        }
    },
    "database_design": {
        "Relational Modeling": {
            "Normalization": "Organize tables to eliminate redundancy (1NF-3NF+) so each fact is stored once.",
            "Denormalization": "Deliberately duplicate data to optimize read performance at the cost of write complexity — a conscious trade-off.",
            "Primary/Foreign Keys": "Primary keys uniquely identify rows; foreign keys enforce referential integrity between tables.",
            "Indexes": "Speed up reads at the cost of slower writes and extra storage; index columns used in WHERE/JOIN/ORDER BY.",
            "Transactions & ACID": "Atomicity, Consistency, Isolation, Durability — guarantees for reliable multi-step operations.",
            "N+1 Query Problem": "Fetching a list then querying per-item in a loop instead of one batched join/query."
        },
        "NoSQL Concepts": {
            "CAP Theorem": "A distributed system can guarantee at most two of Consistency, Availability, and Partition tolerance.",
            "Document Stores": "Store semi-structured JSON-like documents; flexible schema, good for nested/variable data.",
            "Key-Value Stores": "Simple, extremely fast lookups by key; ideal for caching and session storage.",
            "Eventual Consistency": "Replicas may briefly diverge but converge to the same state given enough time without new writes.",
            "Sharding": "Horizontally partition data across multiple nodes by a shard key to scale writes and storage."
        }
    },
    "distributed_systems": {
        "Core Concepts": {
            "Consensus": "Getting distributed nodes to agree on a value despite failures (e.g. Raft, Paxos).",
            "Idempotent Operations": "Design retried operations to be safely repeatable without duplicating side effects.",
            "Load Balancing": "Distribute incoming requests across multiple instances to avoid overloading any single node.",
            "Rate Limiting": "Cap the number of requests a client can make in a window to protect shared resources.",
            "Distributed Tracing": "Propagate a trace ID across service calls to reconstruct a request's full path for debugging.",
            "Leader Election": "A protocol for selecting a coordinating node among peers, with failover if it goes down.",
            "Vector Clocks": "Track causality between events across distributed nodes without relying on synchronized clocks."
        }
    },
    "best_practices": {
        "Clean Code": {
            "Naming": "Use intention-revealing names. Avoid disinformation.",
            "Functions": "Should be small and do only one thing.",
            "Comments": "Code should be self-documenting. Use comments only where code cannot express itself.",
            "Function Arguments": "Prefer 0-2 parameters. Group related parameters into an object beyond that.",
            "Vertical Formatting": "Keep related code close together; order top-down like a newspaper (high-level first)."
        },
        "Error Handling": {
            "Fail Fast": "Stop the current operation as soon as any unexpected error occurs.",
            "Exceptions": "Use exceptions rather than return codes. Don't return null.",
            "Context": "Include enough context in error messages/exceptions to diagnose the issue without a debugger.",
            "Custom Exceptions": "Define domain-specific exception types rather than throwing generic Exception/Error everywhere.",
            "Cleanup": "Use try/finally or context managers (RAII, `with`, `using`) to guarantee resource release even on failure."
        },
        "Concurrency": {
            "Thread Safety": "Ensure shared data is accessed by only one thread at a time or is immutable.",
            "Deadlocks": "Avoid by acquiring locks in a consistent order.",
            "Immutability": "Prefer immutable data structures across threads; they eliminate whole classes of race conditions.",
            "Minimize Shared State": "Favor message passing or actor-style isolation over shared mutable memory.",
            "Avoid Premature Locking": "Lock the smallest critical section possible to reduce contention."
        },
        "API Design": {
            "Idempotency": "Operations can be performed multiple times without changing the result beyond the first call.",
            "Statelessness": "The server does not store any client context between requests.",
            "Versioning": "Version APIs explicitly (URL path, header) so breaking changes don't silently break consumers.",
            "Pagination": "Never return unbounded collections; paginate large result sets by default.",
            "Consistent Errors": "Return errors in a uniform shape (code, message, details) across every endpoint."
        },
        "Testing": {
            "Test Pyramid": "Favor many fast unit tests, fewer integration tests, and a small number of slow end-to-end tests.",
            "AAA Pattern": "Structure tests as Arrange, Act, Assert for readability.",
            "Test Isolation": "Tests should not depend on execution order or shared mutable state between them.",
            "Mocking Boundaries": "Mock external systems (network, DB, clock) at the boundary, not internal collaborators, to avoid brittle tests.",
            "Determinism": "Tests must produce the same result every run; eliminate reliance on real time, randomness, or network flakiness.",
            "Regression Tests": "Add a failing test that reproduces a bug before fixing it, so it can't silently reappear."
        },
        "Performance": {
            "Measure First": "Profile before optimizing; intuition about bottlenecks is frequently wrong.",
            "Big-O Before Constants": "Fix algorithmic complexity issues before micro-optimizing constant factors.",
            "Caching": "Cache expensive, repeatable computations, but invalidate correctly to avoid stale data bugs.",
            "Batch I/O": "Group network/disk operations to amortize fixed overhead (e.g. N+1 query problem).",
            "Lazy Evaluation": "Defer expensive work until the result is actually needed."
        },
        "Security": {
            "Least Privilege": "Grant only the minimum permissions a component needs to function.",
            "Input Validation": "Never trust client input; validate and sanitize at every trust boundary.",
            "Parameterized Queries": "Always use parameterized queries/prepared statements to prevent SQL injection.",
            "Secrets Management": "Never hardcode credentials; use environment variables or a secrets manager.",
            "Defense in Depth": "Layer multiple independent security controls rather than relying on a single check.",
            "Output Encoding": "Escape data on output (HTML/JS/SQL context) to prevent XSS and injection attacks.",
            "Secure Defaults": "Ship features with the safest configuration by default; require explicit opt-in to loosen security."
        },
        "Version Control": {
            "Atomic Commits": "Each commit should represent one logical change and leave the codebase in a working state.",
            "Commit Messages": "Write imperative, descriptive messages (\"Fix null pointer in parser\") explaining why, not just what.",
            "Branching Strategy": "Use short-lived feature branches merged via reviewed pull requests rather than long-lived divergent branches.",
            "Rebase vs Merge": "Rebase local feature branches for a clean linear history; merge for preserving true parallel history on shared branches."
        },
        "Code Review": {
            "Small PRs": "Keep pull requests small and focused so reviewers can give meaningful feedback.",
            "Review for Intent": "Check that the change actually solves the stated problem, not just that the syntax is correct.",
            "Constructive Feedback": "Critique the code, not the author; explain the 'why' behind requested changes."
        },
        "DevOps & CI/CD": {
            "Continuous Integration": "Merge and test small changes frequently against a shared main branch to catch integration issues early.",
            "Continuous Deployment": "Automatically ship every change that passes the pipeline to production, backed by strong automated tests.",
            "Infrastructure as Code": "Define infrastructure declaratively in version-controlled files instead of manual configuration.",
            "Blue-Green Deployment": "Run two identical production environments and switch traffic atomically to minimize downtime/risk.",
            "Canary Releases": "Roll a change out to a small percentage of traffic first to catch problems before a full rollout.",
            "Observability": "Combine logs, metrics, and traces so the internal state of a system can be inferred from its outputs."
        },
        "Documentation": {
            "README First": "Every project should explain what it does, how to install it, and how to run it, up front.",
            "ADR (Architecture Decision Records)": "Record significant technical decisions, their context, and trade-offs considered.",
            "Docs Near Code": "Keep documentation close to the code it describes (docstrings, inline comments) so it stays in sync.",
            "Examples over Prose": "A runnable code example communicates usage faster than a paragraph of explanation."
        }
    }
}

# ---------------------------------------------------------------------------
# Source import: the "read files, learn it, remember it, repeat" step.
# ---------------------------------------------------------------------------

# Directories we never want to pull source out of, wherever they appear.
_IGNORED_DIR_NAMES = {
    "__pycache__", ".git", ".hg", ".svn", ".venv", "venv", "env",
    "node_modules", "build", "dist", "out", "target", ".mypy_cache",
    ".pytest_cache", "site-packages", ".idea", ".vscode", ".next",
    ".gradle", "vendor", "bin", "obj",
}

# Extensions that are essentially always binary/media/compiled.
_BINARY_EXTENSIONS = {
    ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico", ".webp", ".tiff",
    ".pdf", ".zip", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".7z", ".rar",
    ".exe", ".dll", ".so", ".dylib", ".o", ".obj", ".class", ".jar",
    ".pyc", ".pyo", ".pyd", ".woff", ".woff2", ".ttf", ".otf", ".eot",
    ".mp3", ".mp4", ".mov", ".avi", ".wav", ".flac", ".ogg",
    ".db", ".sqlite", ".sqlite3", ".bin", ".dat", ".pkl", ".npy", ".npz",
    ".wasm", ".a", ".lib", ".apk", ".ipa", ".dmg", ".iso",
}

_EXTENSION_LANGUAGE_MAP = {
    ".py": "Python", ".js": "JavaScript", ".ts": "TypeScript", ".tsx": "TypeScript (TSX)",
    ".go": "Go", ".rs": "Rust", ".java": "Java", ".kt": "Kotlin", ".c": "C", ".cpp": "C++",
    ".cs": "C#", ".rb": "Ruby", ".php": "PHP", ".swift": "Swift", ".lua": "Lua", ".sh": "Shell",
    ".sql": "SQL", ".html": "HTML", ".css": "CSS", ".json": "JSON", ".yaml": "YAML", ".yml": "YAML",
    ".toml": "TOML", ".md": "Markdown", ".txt": "Text", ".xml": "XML", ".gradle": "Gradle",
}

# Per-file and total size guards.
_MAX_FILE_BYTES = 300_000       # skip any single file bigger than this
_MAX_TOTAL_BYTES = 20_000_000   # stop embedding more files past this total
_MAX_FILE_COUNT = 3000          # hard cap on number of files embedded

_MAX_LOG_LINES_PRINTED = 40

class _Budget:
    def __init__(self):
        self.file_count = 0
        self.total_bytes = 0

    def has_room(self, size: int) -> bool:
        return (
            self.file_count < _MAX_FILE_COUNT
            and self.total_bytes + size <= _MAX_TOTAL_BYTES
        )

    def add(self, size: int):
        self.file_count += 1
        self.total_bytes += size

def _is_ignored_path(rel_path: Path) -> bool:
    return any(part in _IGNORED_DIR_NAMES for part in rel_path.parts)

def detect_language(name: str) -> str:
    ext = Path(name).suffix.lower()
    return _EXTENSION_LANGUAGE_MAP.get(ext, ext.lstrip(".").upper() + " file" if ext else "Unknown")

def _looks_binary(raw: bytes) -> bool:
    sample = raw[:8192]
    if b"\x00" in sample: return True
    if not sample: return False
    text_bytes = bytes(range(0x20, 0x7F)) + b"\n\r\t\f\b"
    non_text = sum(b not in text_bytes and b < 0x80 for b in sample)
    return (non_text / len(sample)) > 0.30

def _read_and_learn(raw: bytes, display_path: str, budget: _Budget, learn_log, skipped):
    size = len(raw)
    if not budget.has_room(size):
        skipped.append(f"{display_path}: budget exceeded")
        return None
    if size > _MAX_FILE_BYTES:
        skipped.append(f"{display_path}: too large")
        return None
    if Path(display_path).suffix.lower() in _BINARY_EXTENSIONS:
        skipped.append(f"{display_path}: binary extension")
        return None
    if _looks_binary(raw):
        skipped.append(f"{display_path}: looks binary")
        return None

    text = raw.decode("utf-8", errors="replace")
    budget.add(size)
    language = detect_language(Path(display_path).name)
    learn_log.append({"path": display_path, "language": language, "bytes": size})
    return text

def scan_sources(source_path):
    source_path = Path(source_path)
    budget = _Budget()
    learn_log = []
    skipped = []
    files = {}

    if source_path.is_dir():
        for path in sorted(source_path.rglob("*")):
            if path.is_dir() or _is_ignored_path(path.relative_to(source_path)):
                continue
            try:
                raw = path.read_bytes()
                display_path = path.relative_to(source_path).as_posix()
                text = _read_and_learn(raw, display_path, budget, learn_log, skipped)
                if text is not None:
                    files[display_path] = text
            except Exception as e:
                skipped.append(f"{path}: {e}")
    return files, learn_log, skipped

def scan_models(models_path):
    models_path = Path(models_path)
    model_assets = {}
    if models_path.is_dir():
        for path in sorted(models_path.rglob("*")):
            if path.is_dir(): continue
            try:
                raw = path.read_bytes()
                asset_name = path.relative_to(models_path).as_posix()
                if path.suffix.lower() in {".json", ".txt", ".yaml", ".yml"}:
                    try:
                        model_assets[asset_name] = raw.decode("utf-8")
                    except:
                        model_assets[asset_name] = raw
                else:
                    model_assets[asset_name] = raw
            except: pass
    return model_assets

def main():
    parser = argparse.ArgumentParser(description="Compile XEM Knowledge Base")
    parser.add_argument("--source", default="xalme_cli/sources", help="Source directory")
    parser.add_argument("--models", default="xalme_cli/models", help="Models directory")
    args = parser.parse_args()

    xem_tool = XEM()
    knowledge = dict(DEFAULTS)

    # 1. Source Scan
    src_path = Path(args.source)
    if src_path.exists():
        print(f"Scanning source: {src_path}")
        files, learn_log, skipped = scan_sources(src_path)
        knowledge["source_code"] = {
            "metadata": {
                "file_count": len(files),
                "imported_at": datetime.now(timezone.utc).isoformat()
            },
            "files": files
        }
        print(f"Learned {len(files)} files.")

    # 2. Model Scan
    mod_path = Path(args.models)
    if mod_path.exists():
        print(f"Scanning models: {mod_path}")
        knowledge["model_assets"] = scan_models(mod_path)
        print(f"Embedded {len(knowledge.get('model_assets', {}))} model assets.")

    # 3. Compile
    package_dir = Path(__file__).parent / "xalme_cli"
    output_path = package_dir / "xalme.xem"

    result = xem_tool.compile_knowledge(knowledge, output_path)
    print(f"Successfully compiled XEM to: {result}")

if __name__ == "__main__":
    main()
