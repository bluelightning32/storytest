#!/usr/bin/env python3
"""Format C# files with clang-format and check XML docs and raw strings."""

from dataclasses import dataclass
from pathlib import Path
import re
import subprocess
import sys

# XML doc tags that belong on their own block lines (not inline in prose).
BLOCK_TAGS = (
    "summary|remarks|param|typeparam|returns|exception|value|example|para|list|code"
)

# Match C# XML doc comments ("///"), excluding regular comments starting with
# four or more slashes ("////").
DOC_LINE_RE = re.compile(r"^([ \t]*)///(?!/)(.*)$")

# Block-level XML doc tag appearing after other text on the same line
# (e.g., "</param> <param ...>" or "</param> <returns>").
INLINE_BLOCK_TAG_RE = re.compile(rf"^[ \t]*\S.*<({BLOCK_TAGS}|seealso)\b")
ANY_BLOCK_TAG_RE = re.compile(rf"<({BLOCK_TAGS}|seealso)\b")

# Closing block-level tag followed by non-whitespace on the same line
# (e.g., "</summary> trailing text").
CLOSE_BLOCK_TAG_RE = re.compile(rf"^</({BLOCK_TAGS})>$")
TRAILING_AFTER_CLOSE_RE = re.compile(rf"</({BLOCK_TAGS})>[ \t]*[^ \t]")

# Opening/closing XML tag fragment with no closing ">" on the same line.
SPLIT_TAG_TAIL_RE = re.compile(r"^<[a-zA-Z/][^>]*$")

# Punctuation that may validly remain glued after a self-closing tag's "/>"
# (e.g., `<see href="..."/>.`), where inserting a newline would add a space
# before the punctuation.
TRAILING_PUNCT_RE = re.compile(r"^[.,;:!?)}\]]+$")


def discover_cs_files(root: Path) -> list[Path]:
  """List tracked and untracked non-ignored .cs files in the main repository.

  Using `git ls-files` skips git submodules (which have their own formatter)
  and .gitignore'd build outputs (bin/, obj/) automatically while picking up
  new directories without updating this script.
  """
  result = subprocess.run(
      [
          "git",
          "-C",
          str(root),
          "ls-files",
          "-z",
          "--cached",
          "--others",
          "--exclude-standard",
          "--",
          "*.cs",
      ],
      check=True,
      capture_output=True,
  )
  files: list[Path] = []
  for entry in result.stdout.split(b"\0"):
    if not entry:
      continue
    path = root / entry.decode("utf-8")
    # Skip tracked files deleted from disk but not yet staged with git rm.
    if path.is_file():
      files.append(path)
  return files


def get_column_limit(root: Path) -> int:
  """Read clang-format's configured ColumnLimit (defaulting to 80)."""
  result = subprocess.run(
      [
          "clang-format",
          "--dump-config",
          f"--assume-filename={root / '_.cs'}",
      ],
      check=True,
      capture_output=True,
      text=True,
  )
  match = re.search(r"^ColumnLimit:\s*(\d+)", result.stdout, re.MULTILINE)
  if match:
    limit = int(match.group(1))
    if limit > 0:
      return limit
  return 80


@dataclass
class _OpenTag:
  """Tracks an XML tag split across consecutive `///` lines until its `>`."""

  # 1-based line number and original text of the line where the tag opened
  # (used when reporting the violation).
  start_line: int
  start_text: str
  # Column width of leading indentation + "/// " on the line where the tag
  # opened; added to the reconstructed single-line tag length to test whether
  # the tag would fit on its own line within clang-format's ColumnLimit.
  prefix_len: int
  # Accumulated tag text joined across continuation lines with single spaces.
  tag_text: str


def _has_line_wrapping_error(
    body: str,
    closed_split_tag: str | None,
    line_len: int,
    column_limit: int,
) -> bool:
  """Check Rules 2, 3, and 4 on a `///` line (or the remainder after a split tag)."""
  if closed_split_tag is not None:
    # A split tag just closed earlier on this line, so `body` is everything
    # after its closing `>`:
    # - Rule 3: if that tag was a closing block tag (e.g., `</summary>`),
    #   reject any non-whitespace trailing text.
    # - Rule 4: if the line already exceeds `column_limit`, reject trailing
    #   content glued after `>` (e.g., `href="https://...">Add`), except
    #   sentence punctuation after a self-closing tag's `/>`.
    # - Rule 2: *any* block tag in `body` (even separated only by whitespace)
    #   is preceded by the tag that just closed, so it does not start its own
    #   line.
    trailing = body.strip()
    if CLOSE_BLOCK_TAG_RE.match(closed_split_tag) and trailing:
      return True
    if (
        line_len > column_limit
        and trailing
        and not (
            closed_split_tag.endswith("/>")
            and TRAILING_PUNCT_RE.match(trailing)
        )
    ):
      return True
    if ANY_BLOCK_TAG_RE.search(body):
      return True
  elif INLINE_BLOCK_TAG_RE.search(body):
    # Rule 2: reject block-level tags preceded by text on the same line.
    return True

  # Rule 3: reject non-whitespace text after a closing block tag.
  return bool(TRAILING_AFTER_CLOSE_RE.search(body))


def check_xml_doc_lines(
    display_path: str, lines: list[str], column_limit: int
) -> list[str]:
  """Detect common XML doc comment wrapping bugs left behind by clang-format.

  Checks four patterns on genuine `///` lines:
  1. Split XML tags (`<tag...` without `>` on the same line), relaxed only when
     the reconstructed single-line tag exceeds `column_limit` (e.g., long
     `<see href="...">` links). Unclosed tags are always reported.
  2. Block-level XML tags appearing after other text on the same line.
  3. Non-whitespace content following a closing block-level XML tag on the same
     line.
  4. Trailing content glued after `>` on a split-tag closing line that exceeds
     `column_limit` (e.g., `href="https://...">Add`), except sentence
     punctuation after a self-closing tag's `/>`.
  """
  errors: list[str] = []
  open_tag: _OpenTag | None = None

  def report_unclosed() -> None:
    nonlocal open_tag
    if open_tag is not None:
      errors.append(f"{display_path}:{open_tag.start_line}:{open_tag.start_text}")
      open_tag = None

  for line_no, line in enumerate(lines, start=1):
    match = DOC_LINE_RE.match(line)
    if match is None:
      # A non-doc line (including code, blank lines, or `////` comments) ends
      # the current XML doc block; any tag still waiting for `>` is unclosed.
      report_unclosed()
      continue

    indent_len = len(match.group(1))
    body = match.group(2)  # Everything on the line after `///`.
    trimmed = body.strip()

    # `check_body` is the portion of this line still to inspect for Rules 1–3.
    # On a normal line it is the full `body`; if this line closes a split tag
    # from an earlier line, it shrinks to only the text after that closing `>`.
    check_body = body
    closed_split_tag: str | None = None

    if open_tag is not None:
      # Continue accumulating a split XML tag opened on an earlier line.
      # A blank `///` line inside a tag means the tag was never closed properly.
      if not trimmed:
        report_unclosed()
        continue

      gt = trimmed.find(">")
      if gt == -1:
        # Still inside the split tag; append this line and check the next line.
        open_tag.tag_text = f"{open_tag.tag_text} {trimmed}"
        continue

      # Found the closing `>`. Reconstruct the tag as a single line and reject
      # the wrap if it would have fit on its own line within `column_limit`.
      full_tag = f"{open_tag.tag_text} {trimmed[:gt + 1].strip()}"
      if open_tag.prefix_len + len(full_tag) <= column_limit:
        errors.append(
            f"{display_path}:{open_tag.start_line}:{open_tag.start_text}"
        )
      open_tag = None
      closed_split_tag = full_tag
      check_body = trimmed[gt + 1:]

    if _has_line_wrapping_error(
        check_body, closed_split_tag, len(line), column_limit
    ):
      errors.append(f"{display_path}:{line_no}:{line}")

    # Rule 1: check whether a new XML tag opens near the end of this line
    # without closing before EOL. Only the rightmost `<` can be unclosed;
    # record it so subsequent `///` lines can measure its full reconstructed
    # length against `column_limit`.
    lt = check_body.rfind("<")
    if lt != -1:
      tail = check_body[lt:]
      if SPLIT_TAG_TAIL_RE.match(tail):
        # Prefix length is leading indentation plus "/// " (4 chars).
        open_tag = _OpenTag(
            start_line=line_no,
            start_text=line,
            prefix_len=indent_len + 4,
            tag_text=tail.rstrip(),
        )

  # Any tag still open at EOF is unclosed.
  report_unclosed()
  return errors


def _count_quotes(line: str, idx: int) -> int:
  """Count consecutive double-quote characters starting at `idx`."""
  end = idx
  while end < len(line) and line[end] == '"':
    end += 1
  return end - idx


def _find_closing_raw_quotes(line: str, start: int, q_count: int) -> int:
  """Return index after a single-line raw string's closing quotes, or -1.

  Args:
    line: Source line containing the single-line raw string literal.
    start: Character index immediately after the opening quote run.
    q_count: Exact number of consecutive double quotes (>= 3) required to close
      the literal.
  """
  i = start
  n = len(line)
  while i < n:
    if line[i] != '"':
      i += 1
      continue
    run = _count_quotes(line, i)
    if run == q_count:
      return i + run
    i += run
  return -1


def check_raw_string_lines(display_path: str, lines: list[str]) -> list[str]:
  """Detect multiline raw string closing lines that break clang-format.

  clang-format does not support C# raw string literals. Because regular `"..."`
  string literals cannot span unescaped newlines, the leftover third `"` on an
  opening `\"\"\"` line ends at EOL rather than continuing across the body lines
  to form `"" "some stuff" ""`. When clang-format reaches the closing `\"\"\";`
  or `\"\"\");` line, it is back outside any string literal, so it lexes `""`
  followed by an unterminated `";` / `");` string that swallows the trailing
  `)` or `;` and causes mis-indentation or skipped formatting on subsequent
  lines. By contrast, an even quote run like `\"\"\"\"` lexes as pairs of
  empty `""` strings on both lines.
  """
  errors: list[str] = []
  # Cross-line token state:
  # - Block comments: started by `/*` (outside strings/comments), ended by `*/`.
  in_block_comment = False
  # - Verbatim strings: started by `@"`, `$@"`, or `@$"`, ended by a single
  #   `"` (doubled `""` inside a verbatim string is an escaped literal quote).
  in_verbatim_string = False
  # - Multiline raw strings: started by >= 3 `"` (with optional leading `$`)
  #   followed only by spaces/tabs to EOL; ended by a line beginning with
  #   optional spaces/tabs and the exact same count of consecutive `"`.
  raw_string_quotes = 0

  for line_no, line in enumerate(lines, start=1):
    n = len(line)
    i = 0
    check_odd_close = False
    reported = False

    if raw_string_quotes > 0:
      start = n - len(line.lstrip(" \t"))
      q_count = _count_quotes(line, start)
      if q_count != raw_string_quotes:
        continue
      check_odd_close = raw_string_quotes % 2 == 1
      raw_string_quotes = 0
      i = start + q_count

    while i < n:
      if in_block_comment:
        end = line.find("*/", i)
        if end == -1:
          break
        in_block_comment = False
        i = end + 2
        continue

      if in_verbatim_string:
        end = line.find('"', i)
        if end == -1:
          break
        if end + 1 < n and line[end + 1] == '"':
          i = end + 2
        else:
          in_verbatim_string = False
          i = end + 1
        continue

      ch = line[i]
      if ch == "/" and i + 1 < n:
        if line[i + 1] == "/":
          break
        if line[i + 1] == "*":
          in_block_comment = True
          i += 2
          continue

      if ch == "@":
        if i + 1 < n and line[i + 1] == '"':
          in_verbatim_string = True
          i += 2
          continue
        if i + 2 < n and line[i + 1] == "$" and line[i + 2] == '"':
          in_verbatim_string = True
          i += 3
          continue

      if ch == "$" and i + 2 < n and line[i + 1] == "@" and line[i + 2] == '"':
        in_verbatim_string = True
        i += 3
        continue

      if ch == "'":
        i += 1
        while i < n:
          if line[i] == "\\":
            i += 2
            continue
          if line[i] == "'":
            i += 1
            break
          i += 1
        continue

      if ch == '"':
        q_count = _count_quotes(line, i)
        if q_count >= 3:
          rest = line[i + q_count:]
          if not rest.strip(" \t"):
            raw_string_quotes = q_count
            break
          next_i = _find_closing_raw_quotes(line, i + q_count, q_count)
          if next_i == -1:
            break
          i = next_i
          continue
        if q_count == 2:
          i += 2
          continue
        i += 1
        while i < n:
          if line[i] == "\\":
            i += 2
            continue
          if line[i] == '"':
            i += 1
            break
          i += 1
        continue

      if check_odd_close and not reported and ch in (")", ";"):
        errors.append(f"{display_path}:{line_no}:{line}")
        reported = True

      i += 1

  return errors


def main(argv: list[str]) -> int:
  if len(argv) != 1:
    print(f"Usage: {argv[0]}", file=sys.stderr)
    print("Formats the source code files using clang-format.", file=sys.stderr)
    return 1

  root = Path(__file__).resolve().parent
  files = discover_cs_files(root)
  if not files:
    return 0

  subprocess.run(["clang-format", "-i", *(str(p) for p in files)], check=True)

  column_limit = get_column_limit(root)
  bad_xml: list[str] = []
  bad_raw_strings: list[str] = []
  for path in files:
    rel = path.relative_to(root).as_posix()
    lines = path.read_text(encoding="utf-8").splitlines()
    bad_xml.extend(check_xml_doc_lines(rel, lines, column_limit))
    bad_raw_strings.extend(check_raw_string_lines(rel, lines))

  has_error = False
  if bad_xml:
    print(
        "Error: Bad XML doc comment wrapping detected; manual formatting is "
        "necessary for these lines:",
        file=sys.stderr,
    )
    for err in bad_xml:
      print(err, file=sys.stderr)
    has_error = True

  if bad_raw_strings:
    print(
        "Error: Multiline raw string closing line with an odd number of quotes "
        "followed by ')' or ';' breaks clang-format; use an even number of "
        'quotes (e.g., """") or move \')\' / \';\' onto the next line:',
        file=sys.stderr,
    )
    for err in bad_raw_strings:
      print(err, file=sys.stderr)
    has_error = True

  return 1 if has_error else 0


if __name__ == "__main__":
  sys.exit(main(sys.argv))
