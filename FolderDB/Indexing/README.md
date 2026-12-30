# Index

This document explains how the in-memory index is built and what each level of the code can see in it. For the meaning of the stored fields, see [Index Data Model](../../docs/index-data-model.md).

## Files and Records

The index is easier to understand as a database:

- `Files` is the main table. A row is a `FileIndexState`, and the file name is its primary key.
- `Records` is an index of that table by `RecordKey`. A `RecordIndexState` holds the files of one key and the one that is current.

`Files` alone would be enough to answer any question, but finding the files of a record would then mean going through the whole table. `Records` exists only to avoid that.

Inside the engine, a row of `Files` is wrapped in a `RecordFileLink`, which also points to the record. This is another optimization: one lookup by file name finds both the file and its record.

## Access Levels

| Level | Visible |
| --- | --- |
| Public API | the current file of each record |
| Library code without a key lock: `CollectionIndex`, `SharedIndexScope` | any file (`Files`), the current file of each record (`CurrentFiles`) |
| Library code under a key lock: `RecordScope` | any file, the whole record of the locked key |
| `RecordScopedIndexEngine` | everything |

### Public API

Shows only the external business logic. There, a record has exactly one file, so the other files with the same key do not exist for the user.

### Without a Key Lock

Shows everything that can be returned as a momentary snapshot whose data does not contradict itself:

- `FileIndexState` is such a snapshot. It is immutable and replaced only as a whole.
- `RecordIndexState` is not. Its `CurrentFile` and `Files` change separately, so a reader could see a current file that is no longer among the files. That is why only its `CurrentFile` is available, which is a `FileIndexState`.

Two snapshots are not consistent with each other, even if they are taken one right after the other.

The record is hidden because it cannot be returned correctly, not because it must be kept secret. If it is ever needed here, `RecordIndexState` can become an immutable record with an immutable dictionary of files.

### Under a Key Lock

Shows the `RecordIndexState` of the locked key. Nobody else can change it, so its data needs no other guarantees. It must not be used after the lock is released.

The lock protects only its own key. Records of other keys are not available, and their files are still momentary snapshots.
