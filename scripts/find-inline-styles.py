#!/usr/bin/env python3
"""
Scan all .razor files for inline Style="..." attributes and report them.

Usage:
    python3 scripts/find-inline-styles.py                    # list all
    python3 scripts/find-inline-styles.py --fix              # auto-fix (move to .razor.css)

Auto-fix mode creates a .razor.css file per component and replaces inline Style
with a generated class name. Manual review recommended after running --fix.
"""

import argparse
import os
import re
import sys

PROJECT_ROOT = os.path.join(os.path.dirname(__file__), "..")
COMPONENTS_DIR = os.path.join(PROJECT_ROOT, "src", "SealForge.Web", "Components")

# Patterns
STYLE_RE = re.compile(r'\bStyle\s*=\s*"([^"]*)"')
CLASS_RE = re.compile(r'\bClass\s*=\s*"([^"]*)"')
SF_CLASS_COUNTER: dict = {}
USED_CLASSES: set = set()


def find_razor_files():
    """Yield all .razor file paths under Components directory."""
    for root, _dirs, files in os.walk(COMPONENTS_DIR):
        for f in files:
            if f.endswith(".razor"):
                yield os.path.join(root, f)


def extract_existing_classes(content):
    """Collect all Class="..." values to avoid collision."""
    return set(CLASS_RE.findall(content))


def make_class_name(file_path, style_text):
    """Generate a safe, unique class name from the style content."""
    # Use file name without extension as prefix
    basename = os.path.splitext(os.path.basename(file_path))[0]
    # Use first property as discriminator
    prop_match = re.search(r'([a-zA-Z-]+)\s*:', style_text)
    prop = prop_match.group(1).replace("-", "") if prop_match else "custom"
    # Short hash of the style value for uniqueness
    style_hash = str(abs(hash(style_text)) % 10000)

    candidate = f"sf-{basename}-{prop}-{style_hash}"

    SF_CLASS_COUNTER[candidate] = SF_CLASS_COUNTER.get(candidate, 0) + 1
    count = SF_CLASS_COUNTER[candidate]
    if count > 1:
        candidate = f"{candidate}-{count}"

    return candidate


def style_to_css(style_text, class_name):
    """Convert inline style value to a CSS rule block."""
    properties = []
    for prop in style_text.split(";"):
        prop = prop.strip()
        if not prop:
            continue
        properties.append(f"    {prop};")
    if not properties:
        return None
    css = f".{class_name} {{\n"
    css += "\n".join(properties)
    css += "\n}\n"
    return css


def get_razor_css_path(razor_path):
    """Get the companion .razor.css path."""
    return razor_path + ".css"


def ensure_razor_css(razor_path):
    """Create empty .razor.css if it doesn't exist."""
    css_path = get_razor_css_path(razor_path)
    if not os.path.exists(css_path):
        with open(css_path, "w") as f:
            f.write(f"/* Scoped styles for {os.path.basename(razor_path)} */\n")
        print(f"  [CREATED] {os.path.relpath(css_path, PROJECT_ROOT)}")
    return css_path


def fix_file(file_path, dry_run=True):
    """Scan a single .razor file and optionally fix inline styles."""
    rel_path = os.path.relpath(file_path, PROJECT_ROOT)
    with open(file_path, "r") as f:
        content = f.read()

    existing_classes = extract_existing_classes(content)
    matches = list(STYLE_RE.finditer(content))
    if not matches:
        return 0

    if dry_run:
        print(f"\n{rel_path}:")
        for m in matches:
            style_val = m.group(1)
            print(f"  Line ~{content[:m.start()].count(chr(10)) + 1}:  Style=\"{style_val[:60]}{'...' if len(style_val) > 60 else ''}\"")
        return len(matches)

    # Fix mode
    if not matches:
        return 0

    css_path = ensure_razor_css(file_path)
    css_content = ""
    if os.path.exists(css_path):
        with open(css_path, "r") as f:
            css_content = f.read()

    changes = []
    new_content = content

    for m in reversed(matches):
        style_val = m.group(1)
        class_name = make_class_name(file_path, style_val)

        # Ensure unique
        attempts = 0
        base_name = class_name
        while class_name in existing_classes or class_name in USED_CLASSES:
            attempts += 1
            class_name = f"{base_name}-{attempts}"
        USED_CLASSES.add(class_name)

        css_rule = style_to_css(style_val, class_name)
        if css_rule is None:
            continue

        css_content += f"\n{css_rule}"

        # Check if there's an existing Class attribute
        class_match = CLASS_RE.search(content, m.start(), m.end())
        if class_match:
            existing = class_match.group(1)
            # Add our class to existing classes
            new_class = f'{existing} {class_name}'
            new_content = new_content[:class_match.start(1)] + new_class + new_content[class_match.end(1):]
        else:
            # Add Class attribute before the Style attribute
            style_start = m.start()
            # Try to find the tag's existing attributes
            new_content = new_content[:style_start] + f'Class="{class_name}" ' + new_content[style_start:]

        # Remove the Style attribute
        new_content = new_content[:m.start()] + new_content[m.end():]
        changes.append((class_name, style_val[:50]))

    # Write updated razor
    with open(file_path, "w") as f:
        f.write(new_content)

    # Write updated CSS
    with open(css_path, "w") as f:
        f.write(css_content)

    print(f"\n{rel_path}:")
    for class_name, style_preview in changes:
        print(f"  → .{class_name}  (was: Style=\"{style_preview}...\")")
    print(f"  → CSS added to {os.path.relpath(css_path, PROJECT_ROOT)}")

    return len(matches)


def main():
    parser = argparse.ArgumentParser(description="Find and fix inline Style attributes in .razor files")
    parser.add_argument("--fix", action="store_true", help="Auto-fix: move inline styles to .razor.css files")
    args = parser.parse_args()

    total = 0
    files_with_styles = 0

    for razor_file in sorted(find_razor_files()):
        count = fix_file(razor_file, dry_run=not args.fix)
        if count > 0:
            files_with_styles += 1
            total += count

    print(f"\n{'=' * 50}")
    if args.fix:
        print(f"Fixed: {total} inline styles across {files_with_styles} files.")
        print("Review the changes and verify with 'dotnet build'.")
    else:
        print(f"Found: {total} inline styles across {files_with_styles} files.")
        print(f"Run with --fix to auto-migrate to .razor.css files.")
    print(f"{'=' * 50}")

    return 0 if total == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
