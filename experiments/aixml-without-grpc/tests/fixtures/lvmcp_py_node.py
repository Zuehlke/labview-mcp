"""Functions a composed Python Node calls in the suite (t274, t287)."""
from collections import namedtuple


def add(a, b):
    return a + b


def describe(name, count):
    return "%s x%d" % (name, count)


def kind(v):
    """How LabVIEW handed a cluster over (issue #245). Its named tuple is a type of its own, named
    after the wired terminal, with the fields as attributes - no collections.namedtuple."""
    return "named %d,%d" % (v.i, v.j) if hasattr(v, "i") else type(v).__name__


def flip(v):
    """A named tuple with the fields' values swapped, as NI's CrossProduct returns one."""
    return namedtuple("Pair", "i j")(v.j, v.i)
