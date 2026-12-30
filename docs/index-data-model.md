# Index Data Model

This document defines what the in-memory index stores and the terms used. It does not cover when or how the index changes — see [Index Reconciliation Rulebook](./index-reconciliation-rulebook.md) for that.

## Source of Truth

Files on disk are the source of truth. The in-memory index is a lagging, rebuildable representation of the database records identified in those files; it is not a general-purpose inventory of every path on disk.

## FileIndexState

Indexed state of one path:

```text
FileIndexState(RecordKey, FileName, Status, ErrorInfo?, Projection?, Fingerprint, SchemaVersion?)
```

| Field | Meaning |
| --- | --- |
| `RecordKey` | Key of the record the file currently belongs to. |
| `FileName` | Name of the indexed file. |
| `Status` | `Committed` for indexed file state or `Reserved` for a file name claimed by an API write. |
| `ErrorInfo?` | The last observed file error; absent for a reservation or successfully read file. |
| `Projection?` | Decoded record data from the last successful read; absent while a file name is only reserved. |
| `Fingerprint` | For `Committed`, the latest observed file metadata. For `Reserved`, the default value because no file has been observed yet. |
| `SchemaVersion?` | On-disk schema version from the last successful read; absent when versioning is not used or while the file is only reserved. |

The nullable fields are governed by these state invariants:

| State | `ErrorInfo` | `Projection` | `SchemaVersion` |
| --- | --- | --- | --- |
| `Reserved` | absent | absent | absent |
| `Committed`, successfully read, versioned | absent | present | present |
| `Committed`, successfully read, unversioned | absent | present | absent |
| `Committed`, read error | present | keeps the last known-good value | keeps the last known-good value, including absence for an unversioned file |

A path whose key has never been observed is not added to the index. `FileIndexState` represents a database file, not an arbitrary file-system path, and must belong to a `RecordIndexState` so that the index can maintain the `key <-> path` relation, apply the key-lock discipline, and perform winner selection. A file with no known key cannot participate in any of those operations. It remains part of the disk state and an input to reconciliation; after a later successful read reveals its key, `UpsertRecord` adds it to the index.

The following mutations update path state:

| Mutation | Effect |
| --- | --- |
| `UpsertRecord` | Sets `Status` to `Committed`; sets `Projection`, `Fingerprint`, and `SchemaVersion` from a successful read; clears `ErrorInfo`. |
| `UpdateError` | Updates only an existing path state, so it never adds a path. Sets `Status` to `Committed`; sets `Fingerprint` from the failed observation when it has one, and sets `ErrorInfo`; `Projection` and `SchemaVersion` keep their last known-good values. |
| `ReserveFileName` | Adds a `Reserved` state associated with a known record before an API file write. |
| `CommitReservedFileName` | Converts a reservation into committed record state after a successful write. |

`Projection` and `ErrorInfo` are only used as state fields in this document; their internal representation is not specified here.

## RecordIndexState

All paths that share the same key are grouped into one `RecordIndexState`. A record can have multiple files on disk at once — for example during a rename or a conflicting write — but the logical database exposes exactly one file per key: the one selected by `CurrentFileName`.

## CurrentFileName

`CurrentFileName` is the name of the file considered authoritative among all files that share a key. It is selected from the first non-empty group:

1. files without an error or with a transient error;
2. files with a persistent `Unavailable` error;
3. files with a persistent `Invalid` error.

Within the group, the file with the latest `LastWriteTimeUtc` is selected, and if the times are equal, the one with the smallest path. Reserved file names do not participate in the selection.

Every other file with the same key is dormant. A dormant file must not be updated: writing to it changes its `LastWriteTimeUtc` and could make it the new `CurrentFileName` instead of the intended one.

## Fingerprint

A fingerprint is a cheap file-metadata snapshot — file size and `LastWriteTimeUtc` — used to detect whether a file may have changed without reading its contents. `GetFingerprint` reads only this metadata, so it is expected to be much faster than reading and decoding the file.

FolderDB relies on the file system and runtime reliably exposing size and `LastWriteTimeUtc` changes for every kind of edit it needs to observe. An environment that cannot guarantee this is not a good fit for FolderDB.

## SchemaVersion and CurrentSchemaVersion

Schema versioning is optional for a collection. When versioning is enabled, `SchemaVersion` is the version number of a file's on-disk schema. The schema defines how data is represented in the file, for example:

```text
UserV1(int Id, string FullName, SchemaVersion = 1)
UserV2(string Id, string FirstName, string LastName, SchemaVersion = 2)
```

`CurrentSchemaVersion` is the schema version the application currently uses. Because `SchemaVersion` is indexed, the engine can find files that need a format upgrade without reading them.

When versioning is not used, neither files nor decoded records have a schema version. `SchemaVersion` and `CurrentSchemaVersion` are both absent, and reconciliation does not run the file format update decisions.

When reading and decoding succeeds, `ReadFile` returns a record converted to `CurrentSchemaVersion`, together with the file's original on-disk `SchemaVersion`. A missing, unavailable, or invalid file produces the corresponding non-record result instead. Conversion happens in memory only — it does not by itself change the file on disk.
