// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later
//
// Force-included into the tree-sitter grammar sources built for
// wasm32-unknown-unknown by ../cc.sh, which says why. tree-sitter's wasm
// libc headers leave these out.
#include <stdlib.h>
#include <string.h>
#include <ctype.h>
#include <wchar.h>
#include <wctype.h>

#ifndef static_assert
#define static_assert _Static_assert
#endif

/* A worker has no process to exit: a scanner's exit() traps instead. */
#define exit(code) abort()

/* The ASCII classifiers the wasm ctype.h leaves out. */
static inline int isdigit(int c) { return c >= '0' && c <= '9'; }
static inline int isupper(int c) { return c >= 'A' && c <= 'Z'; }
static inline int islower(int c) { return c >= 'a' && c <= 'z'; }
static inline int isalpha(int c) { return isupper(c) || islower(c); }
static inline int isalnum(int c) { return isalpha(c) || isdigit(c); }
static inline int isxdigit(int c) { return isdigit(c) || (unsigned)((c | 32) - 'a') < 6; }
static inline int isspace(int c) { return c == ' ' || (unsigned)(c - '\t') < 5; }
static inline int ispunct(int c) { return isprint(c) && !isalnum(c) && c != ' '; }
static inline int tolower(int c) { return isupper(c) ? c | 32 : c; }
static inline int toupper(int c) { return islower(c) ? c & 0x5f : c; }
