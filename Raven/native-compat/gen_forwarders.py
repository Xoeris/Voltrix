#!/usr/bin/env python3
"""Writes <lib>_fwd.S: one jump stub per symbol, exported as name@LIBC, plus a table the C side fills from glibc at load."""
import sys

names = [n for n in open(sys.argv[1]).read().split() if n]
out = open(sys.argv[2], "w")
out.write(".section .note.GNU-stack,\"\",@progbits\n.data\n.balign 8\n.globl raven_slots\n.hidden raven_slots\nraven_slots:\n")
for n in names:
    out.write(f"slot_{n}: .quad 0\n")
out.write(".quad 0\n.section .rodata\n")
for n in names:
    out.write(f"str_{n}: .string \"{n}\"\n")
out.write(".section .data.rel.ro,\"aw\"\n.balign 8\n.globl raven_names\n.hidden raven_names\nraven_names:\n")
for n in names:
    out.write(f".quad str_{n}\n")
out.write(".quad 0\n.text\n")
for n in names:
    # "@LIBC" (not "@@LIBC"): the library's own unversioned calls keep binding to glibc instead of back to the stub.
    out.write(f".globl raven_fwd_{n}\n.type raven_fwd_{n},@function\nraven_fwd_{n}:\n  jmpq *slot_{n}(%rip)\n.size raven_fwd_{n},.-raven_fwd_{n}\n.symver raven_fwd_{n},{n}@LIBC\n")
