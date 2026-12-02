# Project Compose: bundled Tree-sitter grammars

Compose builds these pinned grammars locally. It does not download parser binaries at runtime.

| Grammar | Source | Version | Archive SHA-256 | License |
|---|---|---:|---|---|
| XML | [tree-sitter-grammars/tree-sitter-xml](https://github.com/tree-sitter-grammars/tree-sitter-xml) | 0.7.0 | `462861bc1312b28165ada0e72b6d8813c0d51dc5986d2867a1b103cbb21424a8` | MIT |
| YAML | [tree-sitter-grammars/tree-sitter-yaml](https://github.com/tree-sitter-grammars/tree-sitter-yaml) | 0.7.2 | `2707d9ff0556ee6c36a77299b4c08e5b2dcbd0d35f0b9688bb2ac8e276025f72` | MIT |

The generated parser sources and license files are in `vendor/`. The build requires CMake and a C compiler.
