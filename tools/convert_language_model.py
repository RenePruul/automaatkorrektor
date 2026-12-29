"""Converts the py3langid model for the Windows app. Needs only NumPy.

    python tools/convert_language_model.py model.npz.xz language-model.bin

`model.npz.xz` is py3langid/data/model.npz.xz from the py3langid 0.4.0 wheel. The values are
kept exactly. The transition table is stored as differences from the row of the start state,
which takes 11 MB of memory instead of 39 MB. The app reads the result in LanguageModel.cs.
Compress it afterwards with tools/compress_language_model.cs (takes a few minutes).
"""

import io
import lzma
import struct
import sys

import numpy as np


def convert(source):
    with lzma.open(source) as file:
        model = np.load(io.BytesIO(file.read()), allow_pickle=False)

    rows = model["nextmove"].reshape(-1, 256)
    row_of_state = model["nextmove_row"].astype("<u2")
    start_row = rows[row_of_state[0]]
    differs = rows != start_row
    row_starts = np.concatenate([[0], np.cumsum(differs.sum(axis=1))])
    weights = model["ptc"]
    classes = "\n".join(model["classes"].tolist()).encode("ascii")

    header = struct.pack(
        "<4s6i",
        b"AKLM",
        1,
        len(classes),
        weights.shape[1],
        weights.shape[0],
        len(row_of_state),
        len(rows),
    )
    parts = [
        classes,
        model["pc"].astype("<f4"),
        row_of_state,
        model["out_feat"].astype("<i4"),
        start_row.astype("<i4"),
        row_starts.astype("<i4"),
        np.nonzero(differs)[1].astype("u1"),
        rows[differs].astype("<i4"),
        weights.astype("<f2"),
    ]
    return header + b"".join(part if isinstance(part, bytes) else part.tobytes() for part in parts)


if __name__ == "__main__":
    with open(sys.argv[2], "wb") as target:
        target.write(convert(sys.argv[1]))
