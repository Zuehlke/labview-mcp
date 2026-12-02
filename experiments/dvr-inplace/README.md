# DVR Read / Write Element in an In Place Element Structure (2026-12-02)

A user's report: the agent placed the In Place Element Structure but could not create the Data
Value Reference Read / Write terminals. Measured and fixed on the pylabview backend; the write-up
is `docs/aixml-backends.md`, "The DVR In Place pair".

- `donor/` (not committed, NI's file): `pylv_extract` of
  `vi.lib\net\SFTP\Low Level Connection\Read Packet.vi`, the one installation VI whose cached NI
  export holds the pair. `harvest_parts.py` cut `parts/inplacepair__dataValRefPoserInterface.xml`
  from it.
- `gen/T232 In Place DVR.vi`: `experiments/aixml-without-grpc/tests/t232_inplace_dvr.xml` composed;
  a run gave 1.5 + 2 = 3.5, -4 + 0.25 = -3.75 and passed an incoming error 42 through.
- `gen/T233 In Place DVR Cluster.vi`: `t233_inplace_dvr_cluster.xml`, a DVR of a cluster with an
  Unbundle / Bundle Elements pair nested inside; count 41 -> 42, -1 -> 0, the name kept.
- `gen/t232-read.xml` -> `rt/T232 In Place DVR.vi`: the reader's export of T232 composed again;
  the same results.
- `refuse.xml`: a double wired into the left half - refused by name, nothing written.
