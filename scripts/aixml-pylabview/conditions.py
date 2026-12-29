"""The condition of a Conditional Disable frame, as text and as LabVIEW's ExpressionInfo.

LabVIEW keeps ` A==B||C!=D ` as its strings and a table of nodes: an operator names its two children, a leaf its string.
Read off NI's Conditional Disable Structure.vi (four comparisons joined by ||) and Weather Simulator.vi (&&, !=), 2026-12-28:
the root is node 0, and each further `|| E` moves the root to the end of the table, puts E behind it and takes node 0 again."""
import re

OPS = {"||": "FB", "&&": "FC", "==": "FD", "!=": "FE"}
NAMES = {v: k for k, v in OPS.items()}
TOKEN = re.compile(r"\s*(\|\||&&|==|!=|[()]|(?:(?!\|\||&&|==|!=)[^()\s])+)")


def parse(text):
    """(op, left, right), a comparison's sides being strings. ValueError for anything else."""
    tokens, at = [], 0
    text = text.strip()
    while at < len(text):
        m = TOKEN.match(text, at)
        if not m:
            raise ValueError(text)
        tokens.append(m.group(1))
        at = m.end()

    def take(want=None):
        if not tokens or (want and tokens[0] != want):
            raise ValueError(text)
        return tokens.pop(0)

    def comparison():
        if tokens and tokens[0] == "(":
            take()
            inner = joined("||")
            take(")")
            return inner
        left = take()
        op = take()
        right = take()
        if op not in ("==", "!=") or left in OPS or right in OPS or "(" in (left, right) or ")" in (left, right):
            raise ValueError(text)
        return op, left, right

    def joined(op):
        below = comparison if op == "&&" else lambda: joined("&&")
        tree = below()
        while tokens and tokens[0] == op:
            take()
            tree = (op, tree, below())
        return tree
    tree = joined("||")
    if tokens:
        raise ValueError(text)
    return tree


def text(tree):
    """The condition as LabVIEW shows it, without the blanks around it."""
    op, left, right = tree
    if op in ("==", "!="):
        return left + op + right
    side = lambda t, last: "(%s)" % text(t) if (op == "&&" and t[0] == "||") or (last and t[0] == op) else text(t)
    return side(left, False) + op + side(right, True)


def symbols(tree):
    """The names it compares, in order."""
    return [tree[1]] if tree[0] in ("==", "!=") else symbols(tree[1]) + symbols(tree[2])


def holds(tree, values):
    """Does it hold where the symbols have these values? One without a value equals nothing."""
    op, left, right = tree
    if op == "||":
        return holds(left, values) or holds(right, values)
    if op == "&&":
        return holds(left, values) and holds(right, values)
    have = values.get(left)
    return (have is not None and have.lower() == right.lower()) == (op == "==")


def table(tree):
    """(strings, nodes), a node being [parent, left, right, kind]: hex texts but `right`, as the heap has them."""
    strings = []

    def rows(t):
        op, left, right = t
        if op in ("==", "!="):
            for s in (left, right):         # each text once
                if s not in strings:
                    strings.append(s)
            return [[None, 1, 2, OPS[op]], [0, None, None, strings.index(left)], [0, None, None, strings.index(right)]]
        out = rows(left)
        moved, n = out[0], len(out)
        for r in out[1:]:
            r[0] = n if r[0] == 0 else r[0]
        out.append(moved)
        moved[0] = 0
        out[0] = [None, n, n + 1, OPS[op]]
        for i, r in enumerate(rows(right)):
            out.append([0 if i == 0 else r[0] + n + 1] + [x if x is None else x + n + 1 for x in r[1:3]] + [r[3]])
        return out
    hx = lambda v: "FF" if v is None else "%02X" % v
    return strings, [[hx(p), hx(a), "-1" if b is None else str(b), k if isinstance(k, str) else "%02X" % k] for p, a, b, k in rows(tree)]


def from_table(strings, nodes):
    """The tree of a table read from a file; ValueError where it is none."""
    def at(i, depth=0):
        p, a, b, kind = nodes[i]
        if depth > 64:
            raise ValueError("a loop")
        if kind.upper() in NAMES and b != "-1":
            return NAMES[kind.upper()], at(int(a, 16), depth + 1), at(int(b), depth + 1)
        return strings[int(kind, 16)]
    try:
        tree = at(0)
        text(tree)
    except (IndexError, TypeError) as e:
        raise ValueError(str(e))
    return tree
