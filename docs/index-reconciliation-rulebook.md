# Index Reconciliation Rulebook

This document describes the decision process for reconciling one file with the in-memory index.

## Chapter 1. Index Model

### The General Model

Files on disk are the source of truth; the index is a lagging, rebuildable representation of their observed state. A user or another process may create, edit, rename, or delete a file directly on disk without going through the library.

```text
files on disk -> reconciliation algorithm -> in-memory index
```

The reconciliation algorithm observes one path and performs two tasks: it reconciles the file with its indexed state (Chapters 1-3), and it keeps the file's on-disk schema and format up to date (Chapter 4).

### The Index

What the index stores (`FileIndexState`, `RecordIndexState`, and `CurrentFileName`) and how fingerprint and schema version are defined is described in [Index Data Model](./index-data-model.md). This chapter and the ones that follow only cover how reconciliation decides to change that state.

### File Formats

Reconciliation also uses these terms:

- **File extension** — the extension of the processed path.
- **Schema version format** — the format in which a record of a schema version is encoded, for example JSON or YAML. It defines the file extension of that version's files. Different schema versions may have different formats.
- **Current schema version format** — the schema version format of `CurrentSchemaVersion`.

A collection without versioning has a single schema version, and therefore a single schema version format.

### The Reconciliation Algorithm

At the highest level, reconciliation has three steps:

```text
collect data -> analyze data -> update the index and file
```

#### Collect Data

The algorithm collects observations through three operations:

| Operation | Result | Meaning |
| --- | --- | --- |
| `GetFingerprint` | `{PresentFile, Fingerprint}` \| `{PresentFile=?, Error}` | Observes whether the file exists, its fingerprint when it exists, and the error when its presence cannot be observed. |
| `GetState` | `{PresentState=1, Fingerprint, SchemaVersion?, Key, CurrentFileName, Error?}` \| `{PresentState=0}` | Reads the indexed state currently associated with the path. |
| `ReadFile` | `{PresentFile=1, Fingerprint, SchemaVersion?, Key, Record}` \| `{PresentFile=1, Fingerprint, Error}` \| `{PresentFile=0, Fingerprint}` \| `{PresentFile=?, Error}` | Reads and decodes the file, producing its complete observed state. |

Fingerprint is defined in [Index Data Model](./index-data-model.md#fingerprint). `GetFingerprint` does not read file contents, so it is expected to be much faster than `ReadFile`.

Each result is an observation made at a particular moment. The algorithm must assume that both the file system and the index may change between observations.

#### Analyze Data

The algorithm compares the observed file and indexed state using these inputs:

| Input | Question |
| --- | --- |
| File presence | Does the file currently exist? |
| State presence | Does the path currently have indexed state? |
| File kind | Is the observed file a record or an error? |
| State kind | Is the indexed state record-like or an error? |
| Key relation | Do the observed and indexed keys match? |
| Fingerprint relation | Do the observed and indexed fingerprints match? |
| Schema relation | Do the observed and indexed schema versions match? |
| Error relation | Do the observed and indexed errors match? |

From the available inputs, the index reconciliation algorithm produces one of these decisions. A decision mutates at most two keys, so it is described as two parts: the `indexedKey` part mutates the key the path is currently attached to in the index, and the `diskKey` part mutates the key read from the file.

| Decision | indexedKey part | diskKey part | Meaning |
| --- | --- | --- | --- |
| `Skip` | — | — | The observed file and indexed state are already consistent, or there is nothing that can be indexed. |
| `ReadFile` | — | — | More data is required; read the file and continue analysis. |
| `Delete` | `Delete` | — | Remove the path from its indexed key. |
| `UpsertRecord` | — | `UpsertRecord` | Add or update readable record state. |
| `UpdateError` | `UpdateError` | — | Update the state of an indexed path to an error. |
| `Delete`, then `UpsertRecord` | `Delete` | `UpsertRecord` | Move the path from the indexed key to the key read from the file. |

An empty part changes nothing. `ReadFile` is not a terminal decision, so it has no parts at all: it continues the analysis instead of changing the index. `UpdateError` belongs to the `indexedKey` part because an error file has no readable key, so error state can only update a path already attached to an indexed key. It never adds a path to the index.

The file update algorithm produces one of these decisions:

| Decision | Meaning |
| --- | --- |
| `DoNothing` | Do not change the file. |
| `UpdateFile` | Atomically write the decoded record in the current schema version format and obtain a new fingerprint. If the file extension differs from that format, the record gets a new file name with its extension. |

#### Update the Index

`Skip` completes index reconciliation without changing the index. Every other decision changes it, and each of its parts must be executed while holding the lock on the key that part mutates. [The Lock Boundary](#the-lock-boundary) explains why those locks are needed and how they are acquired, and [Chapter 3](#chapter-3-retry-decision) explains what happens when the held locks turn out not to cover every part. The executable algorithm is defined in [Chapter 5. Algorithm Implementation](#chapter-5-algorithm-implementation).

### Why the Decision Model Is Exhaustive

The index determines what records the database exposes to its users. A wrong decision can hide a valid record, retain a deleted record, attach a file to the wrong key, or replace useful state with an error. User data is the most important part of the database, so the decision process must explicitly cover every relevant situation.

The direct approach would be one truth table with every combination of every input. With `N` independent binary inputs, that table has `2^N` rows and `N` input columns. The eight modeled inputs in this rulebook are seven binary inputs and the three-valued `PF`, so that table starts with `3 * 2^7 = 384` rows. Such a table is difficult to review and mostly consists of duplicate or impossible situations. For example, the relation between file and indexed keys is unavailable when either side has no key.

Instead, the rulebook uses a series of connected tables. Each table fixes some inputs, disables inputs that are no longer meaningful, and delegates the remaining cases to a smaller table. These tables form a decision tree. The tree is shorter than the full truth table while still making the complete reachable decision space reviewable.

### The Read Boundary

`ReadFile` is expensive because it performs file I/O and parses the contents. Many situations can be resolved using only `GetFingerprint` and `GetState`, so the decision chain is split by the read boundary:

```text
pre-read decision tree -> ReadFile, only when required -> post-read decision tree
```

The most important hot path is an existing readable indexed file whose fingerprint has not changed and which does not require a file format update. Reading file attributes for `GetFingerprint` is nearly instantaneous compared with reading and decoding the file. In that case, the pre-read trees return `Skip` and `DoNothing`, avoiding `ReadFile` entirely.

The two trees are different because they operate on different available data. Before `ReadFile`, the file key, file error, and complete post-read fingerprint are not available. After `ReadFile`, the algorithm can compare the complete observed file state with the index.

### The Lock Boundary

*This section derives the two-pass locking shape in prose and sketch pseudocode. [Chapter 5](#chapter-5-algorithm-implementation) gives the exact functions this sketch previews.*

In a concurrent environment, every index mutation and file format update must happen under key locks that cover the affected records. Both operations must be based on observations confirmed while those records are locked. Otherwise, one reconciliation worker could act on an older file state and overwrite a newer index or file state observed by another worker.

The strict form of the algorithm would therefore collect data and execute the decision while holding the required key locks:

```text
Lock()
fingerprint = GetFingerprint()
state = GetState()
decisions = MakePreReadDecisions(fingerprint, state)
if either decision requires ReadFile:
    readResult = ReadFile(path)
    decisions = MakePostReadDecisions(readResult, state)
ExecuteDecisions(decisions)
```

However, the complete lock set is not always known before the file is read. The indexed state may belong to one key, while the file on disk may contain another key. A new file may have no indexed key at all, and deciding whether an outdated file is the current file also requires its decoded key. If the algorithm locks only the keys known before the read, the decisions may still discover a different or additional key that must be locked. A strict locked implementation would then need a second pass with the correct locks:

```text
Lock()
fingerprint = GetFingerprint()
state = GetState()
decisions = MakePreReadDecisions(fingerprint, state)
if either decision requires ReadFile:
    readResult = ReadFile(path)
    decisions = MakePostReadDecisions(readResult, state)

Lock()
fingerprint = GetFingerprint()
state = GetState()
decisions = MakePreReadDecisions(fingerprint, state)
if either decision requires ReadFile:
    readResult = ReadFile(path)
    decisions = MakePostReadDecisions(readResult, state)
ExecuteDecisions(decisions)
```

This first lock rarely gives a useful benefit. Most unchanged files are resolved by `Skip` and `DoNothing` before `ReadFile`, and neither result requires locked work. When a file does need to be read, the read result can be treated as speculative and checked again after the required key locks are acquired. If the fingerprint observed under the locks still matches the cached read result, the read result is still valid for the locked decisions. If the fingerprint changed, the file is read again.

This avoids holding key locks during file I/O and decoding. It also keeps the hot path for already-current files lock-free. The first pass is used only to discover whether the index or file requires locked work and which keys it may affect. Decisions from the first pass are never executed directly.

The final shape of the algorithm is:

```text
without key locks:
    fingerprint = GetFingerprint()
    state = GetState()
    decisions = MakePreReadDecisions(fingerprint, state)
    if either decision requires ReadFile:
        readResult = ReadFile(path)
        decisions = MakePostReadDecisions(readResult, state)
    Skip + DoNothing -> return
    otherwise -> acquire key locks required key locks

with required key locks:
    fingerprint = GetFingerprint()
    state = GetState()
    decisions = MakePreReadDecisions(fingerprint, state)
    if either decision requires ReadFile:
        readResult = ReadFile(path)
        decisions = MakePostReadDecisions(readResult, state)
    ExecuteDecisions(decisions)
```

## Chapter 2. Decision Tables

This chapter derives the complete reconciliation decision tree. It formalizes which inputs are available in each situation, removes impossible combinations, and maps every reachable combination to a decision.

### Codes

Meanings:

| Code | Name | Values | Meaning |
| --- | --- | --- | --- |
| `PF` | Present File | `0`, `1`, `?` | The observed file exists on disk. |
| `PS` | Present State | `0`, `1` | The path has indexed state. |
| `EF` | Error File | `0`, `1` | The observed file is an error instead of a record. |
| `ES` | Error State | `0`, `1` | The indexed state is an error instead of record-like state. |
| `RK` | Relation Key | `same`, `different` | Relation between observed key and indexed key. |
| `RF` | Relation Fingerprint | `same`, `different` | Relation between observed fingerprint and indexed fingerprint. |
| `RS` | Schema Relation | `same`, `different` | Relation between observed on-disk schema version and indexed schema version. |
| `RE` | Relation Error | `same`, `different` | Relation between observed error and indexed error. |

Sets:

```text
U = {PF, PS, EF, ES, RK, RF, RS, RE}
```

Notation:

- `0` = false.
- `1` = true.
- `{}` = empty set.
- `Disabled` = decision inputs unavailable to the current table.
- `Disables` = decision inputs made unavailable by the current row values.
- `Available` = decision inputs available to the current row.
- In table rows, `Available` is calculated after applying `Disables`.

Formula:

```text
Available = U - Fixed - Disabled - Disables
```

### Availability Rules

| Values | Disables |
| --- | --- |
| `PF=0` | `{EF, RK, RF, RS, RE}` |
| `PF=?` | `{RK, RF, RS}` |
| `PS=0` | `{ES, RK, RF, RS, RE}` |
| `EF=1` | `{RK, RS}` |
| `EF=0` | `{RE}` |
| `ES=0` | `{RE}` |

### Pre-Read Decision

The executable reconciliation algorithm starts with the pre-read decision. It may decide early when the decision does not require file contents.

Before `ReadFile`, the algorithm can only observe file presence and fingerprint, or an error when the file cannot be examined, through `GetFingerprint`, and indexed state through `GetState`. The observed file kind, observed file key, and observed on-disk schema version are not available yet, so `EF`, `RK`, and `RS` are disabled. Because `RE` compares observed and indexed errors, it is available only when `GetFingerprint` returns an error.

Additional availability rules for the pre-read decision phase:

| Values | Disables |
| --- | --- |
| `PF=1` | `{RE}` |

#### Table 1.1. Presence

```text
Fixed = {}
Disabled = {EF, RK, RS}
Available = {PF, PS, ES, RF, RE}
```

| PF | PS | Disables | Available | Decision | Reason |
| --- | --- | --- | --- | --- | --- |
| 0 | 0 | `{ES, RF, RE}` | `{}` | `Skip` | The file and indexed state are absent before read: current. |
| 0 | 1 | `{RF, RE}` | `{ES}` | [Table 1.2](#table-12-missing-file) | |
| 1 | 0 | `{ES, RF, RE}` | `{}` | `ReadFile`, then [Post-Read Decision](#post-read-decision) | The file is new to the index and must be read before it can be indexed. |
| 1 | 1 | `{RE}` | `{ES, RF}` | [Table 1.3](#table-13-existing-file) | |
| ? | 0 | `{ES, RF, RE}` | `{}` | `Skip` | The file key is unknown, so there is nothing to index. |
| ? | 1 | `{RF}` | `{ES, RE}` | [Table 1.4](#table-14-unavailable-file) | |

#### Table 1.2. Missing File

```text
Fixed = {PF=0, PS=1}
Disabled = {EF, RK, RF, RS, RE}
Available = {ES}
```

| ES | Disables | Available | Decision |
| --- | --- | --- | --- |
| 0 | `{}` | `{}` | `Delete` |
| 1 | `{}` | `{}` | `Delete` |

The file is absent on disk, so its indexed state must be deleted.

#### Table 1.3. Existing File

```text
Fixed = {PF=1, PS=1}
Disabled = {EF, RK, RS, RE}
Available = {ES, RF}
```

| ES | RF | Disables | Available | Decision | Reason |
| --- | --- | --- | --- | --- | --- |
| 0 | same | `{}` | `{}` | `Skip` | The indexed state is record-like and the pre-read fingerprint matches, so the file contents do not need to be read. |
| 0 | different | `{}` | `{}` | `ReadFile`, then [Post-Read Decision](#post-read-decision) | The record-like indexed state may be stale. |
| 1 | same | `{}` | `{}` | `ReadFile`, then [Post-Read Decision](#post-read-decision) | A readable file with the same fingerprint still requires `UpsertRecord` to recover from indexed error state. |
| 1 | different | `{}` | `{}` | `ReadFile`, then [Post-Read Decision](#post-read-decision) | The indexed error state may be stale. |

#### Table 1.4. Unavailable File

```text
Fixed = {PF=?, PS=1}
Disabled = {EF, RK, RF, RS}
Available = {ES, RE}
```

| ES | Disables | Available | Decision |
| --- | --- | --- | --- |
| 0 | `{RE}` | `{}` | `UpdateError` |
| 1 | `{}` | `{RE}` | [Table 1.5](#table-15-error-file) |

The observed file is an error, so the indexed state must be reconciled to error state.

#### Table 1.5. Error File

```text
Fixed = {PF=?, PS=1, ES=1}
Disabled = {EF, RK, RF, RS}
Available = {RE}
```

| RE | Disables | Available | Decision |
| --- | --- | --- | --- |
| same | `{}` | `{}` | `Skip` |
| different | `{}` | `{}` | `UpdateError` |

#### Compact Pre-Read Decision Tree

```text
GetFingerprint -> PF, pre-read file fingerprint or error
GetState       -> PS, ES, indexed state
├─ PF=0, PS=0 -> Skip
├─ PF=0, PS=1 -> Delete
├─ PF=1, PS=0 -> ReadFile -> Post-Read Decision
├─ PF=1, PS=1
│  ├─ ES=0, RF=same -> Skip
│  └─ otherwise     -> ReadFile -> Post-Read Decision
├─ PF=?, PS=0 -> Skip
└─ PF=?, PS=1
   ├─ ES=1, RE=same -> Skip
   └─ otherwise     -> UpdateError
```

### Post-Read Decision

The post-read decision starts when the pre-read decision returns `ReadFile`. It reads the file, builds post-read inputs, and delegates to the complete reconciliation tables below.

Because `ReadFile` produces a new `{PresentFile, Fingerprint, SchemaVersion?}` observation, the post-read values of `PF` and `RF` are different observations from the values used in the pre-read decision.

`EF=1` is fixed whenever `PF=?`: `ReadFile` returns `PF=?` only together with its error.


#### Table 2.1. Presence

```text
Fixed = {}
Disabled = {}
Available = {PF, PS, EF, ES, RK, RF, RS, RE}
```

| PF | PS | Disables | Available | Decision | Reason |
| --- | --- | --- | --- | --- | --- |
| 0 | 0 | `{EF, ES, RK, RF, RS, RE}` | `{}` | `Skip` | The file and indexed state are absent: current. |
| 0 | 1 | `{EF, RK, RF, RS, RE}` | `{ES}` | [Table 2.2](#table-22-missing-file) | |
| 1 | 0 | `{ES, RK, RF, RS, RE}` | `{EF}` | [Table 2.3](#table-23-new-file) | |
| 1 | 1 | `{}` | `{EF, ES, RK, RF, RS, RE}` | [Table 2.4](#table-24-content-kind) | |
| ? | 0 | `{ES, RK, RF, RS, RE}` | `{}` | `Skip` | The file key is unknown, so there is nothing to index. |
| ? | 1 | `{RK, RF, RS}` | `{ES, RE}` | [Table 2.8](#table-28-unavailable-file) | |

#### Table 2.2. Missing File

```text
Fixed = {PF=0, PS=1}
Disabled = {EF, RK, RF, RS, RE}
Available = {ES}
```

| ES | Disables | Available | Decision |
| --- | --- | --- | --- |
| 0 | `{}` | `{}` | `Delete` |
| 1 | `{}` | `{}` | `Delete` |

The file is absent on disk, so its indexed state must be deleted.

#### Table 2.3. New File

```text
Fixed = {PF=1, PS=0}
Disabled = {ES, RK, RF, RS, RE}
Available = {EF}
```

| EF | Disables | Available | Decision | Reason |
| --- | --- | --- | --- | --- |
| 0 | `{}` | `{}` | `UpsertRecord` | The file is readable and absent from the index: add it. |
| 1 | `{}` | `{}` | `Skip` | The file key is unknown, so no `RecordIndexState`, key lock, or `key <-> path` relation can be established. Keep the path as disk state only; a later successful read can add it to the index. |

#### Table 2.4. Content Kind

```text
Fixed = {PF=1, PS=1}
Disabled = {}
Available = {EF, ES, RK, RF, RS, RE}
```

| EF | ES | Disables | Available | Decision | Reason |
| --- | --- | --- | --- | --- | --- |
| 0 | 0 | `{RE}` | `{RK, RF, RS}` | [Table 2.5](#table-25-record-state-comparison) | |
| 1 | 0 | `{RK, RS, RE}` | `{RF}` | `UpdateError` | The indexed record state differs from the file: reconcile it as error state. |
| 0 | 1 | `{RE}` | `{RK, RF, RS}` | [Table 2.6](#table-26-record-recovery-from-error) | |
| 1 | 1 | `{RK, RS}` | `{RF, RE}` | [Table 2.7](#table-27-error-comparison) | |

#### Table 2.5. Record State Comparison

```text
Fixed = {PF=1, PS=1, EF=0, ES=0}
Disabled = {RE}
Available = {RK, RF, RS}
```

| RK | RF | RS | Disables | Available | Decision | Reason |
| --- | --- | --- | --- | --- | --- | --- |
| same | same | same | `{}` | `{}` | `Skip` | The indexed record matches the file: current. |
| same | same | different | `{}` | `{}` | `UpsertRecord` | The indexed schema version must be actual. |
| same | different | same | `{}` | `{}` | `UpsertRecord` | The indexed record must be actual. |
| same | different | different | `{}` | `{}` | `UpsertRecord` | The indexed state must be actual. |
| different | same | same | `{}` | `{}` | `Delete`, then `UpsertRecord` | The indexed key must be actual. |
| different | same | different | `{}` | `{}` | `Delete`, then `UpsertRecord` | The indexed key must be actual. |
| different | different | same | `{}` | `{}` | `Delete`, then `UpsertRecord` | The indexed key must be actual. |
| different | different | different | `{}` | `{}` | `Delete`, then `UpsertRecord` | The indexed key must be actual. |

#### Table 2.6. Record Recovery From Error

```text
Fixed = {PF=1, PS=1, EF=0, ES=1}
Disabled = {RE}
Available = {RK, RF, RS}
```

| RK | RF | RS | Disables | Available | Decision |
| --- | --- | --- | --- | --- | --- |
| same | same | same | `{}` | `{}` | `UpsertRecord` |
| same | same | different | `{}` | `{}` | `UpsertRecord` |
| same | different | same | `{}` | `{}` | `UpsertRecord` |
| same | different | different | `{}` | `{}` | `UpsertRecord` |
| different | same | same | `{}` | `{}` | `Delete`, then `UpsertRecord` |
| different | same | different | `{}` | `{}` | `Delete`, then `UpsertRecord` |
| different | different | same | `{}` | `{}` | `Delete`, then `UpsertRecord` |
| different | different | different | `{}` | `{}` | `Delete`, then `UpsertRecord` |

The indexed error state can be recovered.

#### Table 2.7. Error Comparison

```text
Fixed = {PF=1, PS=1, EF=1, ES=1}
Disabled = {RK, RS}
Available = {RF, RE}
```

| RF | RE | Disables | Available | Decision | Reason |
| --- | --- | --- | --- | --- | --- |
| same | same | `{}` | `{}` | `Skip` | The indexed error matches the file: current. |
| same | different | `{}` | `{}` | `UpdateError` | The indexed error differs from the file: reconcile it. |
| different | same | `{}` | `{}` | `UpdateError` | The indexed fingerprint differs from the file: reconcile it. |
| different | different | `{}` | `{}` | `UpdateError` | The indexed error and fingerprint differ from the file: reconcile them. |

#### Table 2.8. Unavailable File

```text
Fixed = {PF=?, PS=1, EF=1}
Disabled = {RK, RF, RS}
Available = {ES, RE}
```

| ES | Disables | Available | Decision |
| --- | --- | --- | --- |
| 0 | `{RE}` | `{}` | `UpdateError` |
| 1 | `{}` | `{RE}` | [Table 2.9](#table-29-unavailable-file-error-comparison) |

The observed file is an error, so the indexed state must be reconciled to error state.

#### Table 2.9. Unavailable File Error Comparison

```text
Fixed = {PF=?, PS=1, EF=1, ES=1}
Disabled = {RK, RF, RS}
Available = {RE}
```

| RE | Disables | Available | Decision |
| --- | --- | --- | --- |
| same | `{}` | `{}` | `Skip` |
| different | `{}` | `{}` | `UpdateError` |

#### Compact Post-Read Decision Tree

```text
ReadFile -> PF, file fingerprint, file key, file error
Use current GetState result -> PS, ES, indexed state
├─ PF=0, PS=0 -> Skip
├─ PF=0, PS=1 -> Delete
├─ PF=1, PS=0
│  ├─ EF=0 -> UpsertRecord
│  └─ EF=1 -> Skip
├─ PF=1, PS=1
│  ├─ EF=0, ES=0
│  │  ├─ RK=same, RF=same, RS=same -> Skip
│  │  ├─ RK=same, otherwise        -> UpsertRecord
│  │  └─ RK=different              -> Delete, then UpsertRecord
│  ├─ EF=1, ES=0 -> UpdateError
│  ├─ EF=0, ES=1
│  │  ├─ RK=same      -> UpsertRecord
│  │  └─ RK=different -> Delete, then UpsertRecord
│  └─ EF=1, ES=1
│     ├─ RF=same, RE=same -> Skip
│     └─ otherwise        -> UpdateError
├─ PF=?, PS=0 -> Skip
└─ PF=?, PS=1
   ├─ ES=1, RE=same -> Skip
   └─ otherwise     -> UpdateError
```

## Chapter 3. Retry Decision

File reconciliation produces two independent decisions. The reconciliation decision from Chapter 2 determines whether and how the index should change. The retry decision determines whether the complete reconciliation operation should run again and, if so, which delay policy the scheduler should use.

A retry does not imply that the reconciliation decision failed. For example, a transient read error can be written to an already known indexed key while still requesting another reconciliation attempt because the error may disappear. Conversely, a persistent read error can be represented in the index without requesting another attempt.

Reconciliation can also discover that the held key locks do not cover the keys required by the current decision. This is where the two parts of a decision stop being an abstraction: the `indexedKey` part may be covered while the `diskKey` part is not. The covered part executes, and the remaining part cannot execute safely. Only now can that leftover be accounted for, because the required keys are already known and a retry can acquire the correct locks and finish the decision from the current disk state.

The order matters and is not symmetric. The `indexedKey` part detaches the path from its indexed key, which is always safe to do on its own. The `diskKey` part attaches the path to the key read from the file, which is not safe while the path is still attached to another key. A decision may therefore stop after its `indexedKey` part, but never after its `diskKey` part alone.

This chapter defines only the retry decision produced by reconciliation. It does not define the scheduler implementation. A scheduler may use any queue and backoff algorithm that preserves the following contract:

| Decision | Meaning |
| --- | --- |
| `Complete` | Do not schedule another reconciliation attempt. |
| `RetryWithBackoff` | Schedule another attempt using the continuing backoff progression. |
| `RetryWithMinBackoff` | Schedule another attempt using the minimum delay and restart the backoff progression. |

Before every normal return, reconciliation decides whether the file needs another reconciliation attempt. The decision depends on the following inputs:

| Code | Name | Values | Meaning |
| --- | --- | --- | --- |
| `EF` | Error File | `0`, `1` | Did the latest file observation produce an error? |
| `TE` | Transient Error | `0`, `1` | Is the file error transient? |
| `KM` | Key Lock Mismatch | `0`, `1` | Do the held key locks fail to cover the keys required by the reconciliation decision? |

Sets:

```text
R = {EF, TE, KM}
```

The retry decision does not depend on which reconciliation decision was selected. It depends only on the file error and whether the selected decision can be executed under the held key locks.

### Availability Rules

| Values | Disables |
| --- | --- |
| `EF=0` | `{TE}` |

#### Table 3.1. Retry Conditions

```text
Fixed = {}
Disabled = {}
Available = {EF, TE, KM}
```

| EF | KM | Disables | Available | Decision | Reason |
| --- | --- | --- | --- | --- | --- |
| 0 | 0 | `{TE}` | `{}` | `Complete` | No retry condition was observed. |
| 0 | 1 | `{TE}` | `{}` | `RetryWithMinBackoff` | The decision cannot execute under the held locks, but the required keys are now known. Retry with the minimum delay to acquire the correct locks. |
| 1 | 0 | `{}` | `{TE}` | [Table 3.2](#table-32-error-persistence) | |
| 1 | 1 | `{}` | `{TE}` | [Table 3.3](#table-33-key-lock-mismatch-precedence) | |

#### Table 3.2. Error Persistence

```text
Fixed = {EF=1, KM=0}
Disabled = {}
Available = {TE}
```

| TE | Disables | Available | Decision | Reason |
| --- | --- | --- | --- | --- |
| 0 | `{}` | `{}` | `Complete` | Automatically repeating reconciliation is not expected to resolve a persistent error. |
| 1 | `{}` | `{}` | `RetryWithBackoff` | A transient error may disappear, so retry while continuing the backoff progression. |


#### Table 3.3. Key Lock Mismatch Precedence

```text
Fixed = {EF=1, KM=1}
Disabled = {}
Available = {TE}
```

| TE | Disables | Available | Decision | Reason |
| --- | --- | --- | --- | --- |
| 0 | `{}` | `{}` | `RetryWithMinBackoff` | The error could not be written to the index under the held locks. The required keys are now known, so retry with the minimum delay. |
| 1 | `{}` | `{}` | `RetryWithMinBackoff` | The key lock mismatch takes priority for this attempt. Retry with the minimum delay using the now-known keys. If the transient error persists after the lock mismatch is resolved, a later attempt will continue with regular backoff. |

#### Compact Retry Decision Tree

```text
Retry inputs -> EF, TE, KM
├─ KM=1             -> RetryWithMinBackoff
├─ EF=1, TE=1       -> RetryWithBackoff
└─ otherwise         -> Complete
```

The key lock mismatch branch comes first because it prevented the current reconciliation decision from executing and the required lock set is already known. Once that mismatch is resolved, a transient file error that remains follows the regular backoff branch on subsequent attempts.

## Chapter 4. File Format Update

This chapter applies only when schema versioning is enabled and `CurrentSchemaVersion` has a value. When versioning is not used, `CurrentSchemaVersion` is absent and reconciliation skips the entire file format update flow: it does not calculate `FileUpdateIntent` or `FileUpdateDecision` and performs only index reconciliation.

This chapter uses `SchemaVersion`, `CurrentSchemaVersion`, `CurrentFileName`, and `Fingerprint` as defined in [Index Data Model](./index-data-model.md), and the file extension, schema version format, and current schema version format as defined in [File Formats](#file-formats).

`ReadFile` converts a record to `CurrentSchemaVersion` and returns it alongside the file's original on-disk `SchemaVersion`; this conversion happens in memory and does not itself change the file on disk. Updating the file requires writing the record back to disk in the current schema version format and then writing the resulting new file state to the index.

The file update is part of full reconciliation: it uses an already obtained `ReadResult`, runs under the same key locks, and changes the observed file state, which must then be reflected in the index. A user operation that reads a file on its own does not trigger this update — it may return the converted record without waiting for an additional disk write. The update happens later, in a background reconciliation pass.

`FileUpdateIntent` is determined alongside `IndexDecision` during the Pre-Read and Post-Read Decisions. The final `FileUpdateDecision` is made after the `IndexDecision` from [Chapter 2](#chapter-2-decision-tables) has been applied to the index. This ordering lets the index first establish the up-to-date path-to-key relation and recalculate `CurrentFileName`. Only then can reconciliation reliably determine whether the processed file is the one selected by `CurrentFileName`.

```text
make Pre-Read IndexDecision and FileUpdateIntent
    -> read and decode file when either decision requires it
    -> make Post-Read IndexDecision and FileUpdateIntent
    -> execute IndexDecision
    -> recalculate CurrentFileName
    -> make FileUpdateDecision from FileUpdateIntent and CF
    -> execute UpdateFile when selected
    -> reconcile the write result into index
```

### Inputs

The file update trees use the inputs, availability rules, and observation boundaries from the Pre-Read and Post-Read Decisions in [Chapter 2](#chapter-2-decision-tables). Two new inputs are added to the general set `U`:

| Code | Name | Values | Meaning |
| --- | --- | --- | --- |
| `AS` | Actual Schema | `0`, `1` | Whether the file's schema version equals `CurrentSchemaVersion`. |
| `CF` | Current File | `0`, `1` | Whether the processed file name matches the record's `CurrentFileName`. |

```text
M = U ∪ {AS, CF}
  = {PF, PS, EF, ES, RK, RF, RS, RE, AS, CF}
```

### Availability Rules

The availability rules are the rules from [Chapter 2](#chapter-2-decision-tables) together with the following additions.

During the Pre-Read Decision, `AS` and `CF` come from the indexed state. They describe the observed file only when the index contains a record-like state with the same fingerprint:

| Values | Disables |
| --- | --- |
| `PS=0` | `{AS, CF}` |
| `PF=0` | `{AS, CF}` |
| `PF=?` | `{AS, CF}` |
| `ES=1` | `{AS, CF}` |
| `RF=different` | `{AS, CF}` |

During the Post-Read Decision, `AS` comes from a successful `ReadResult`:

| Values | Disables |
| --- | --- |
| `PF=0` | `{AS}` |
| `EF=1` | `{AS}` |

The Post-Read Decision does not use `CF` immediately after reading the file because `CF` is calculated again from the updated index after executing `IndexDecision`. That new value is then used to determine the final file update decision.

Therefore, the pre-read `CF` and the `CF` observed after executing `IndexDecision` are different observations. The first avoids reading a dormant file when the index already describes its state reliably. The second determines whether the file that was read may be updated.

### Decisions

The file update decision tables used by the Pre-Read and Post-Read Decisions return a `FileUpdateIntent`:

| Intent | Meaning |
| --- | --- |
| `DoNothing` | No additional file format update action is required. |
| `ReadFile` | Read the file to obtain the data required to decide whether its format should be updated. |
| `UpdateIfCurrentFile` | After executing `IndexDecision`, bring the file to the current schema version and its format if this is the record's current file. |

After executing `IndexDecision`, `UpdateIfCurrentFile` is resolved into the final `FileUpdateDecision` described in [File Update Decision](#file-update-decision).

### Pre-Read File Update Intent

The pre-read tree determines whether the file must be read to update its schema version. If the index reliably shows that the file is dormant or already up to date, the tree completes without reading it. Whenever it is unknown whether the schema is current or whether the file represents the current record, the tree requires a read.

#### Table 4.1. Presence

```text
Fixed = {}
Disabled = {EF, RK, RS}
Available = {PF, PS, ES, RF, RE, AS, CF}
```

| PF | PS | Disables | Available | FileUpdateIntent | Reason |
| --- | --- | --- | --- | --- | --- |
| 0 | 0 | `{ES, RF, RE, AS, CF}` | `{}` | `DoNothing` | There is no file to update. |
| 0 | 1 | `{RF, RE, AS, CF}` | `{ES}` | [Table 4.2](#table-42-missing-file) | |
| 1 | 0 | `{ES, RF, RE, AS, CF}` | `{}` | `ReadFile`, then [Post-Read Decision](#post-read-file-update-intent) | The file must be read to determine its key, schema version, and relation to the current record. |
| 1 | 1 | `{RE}` | `{ES, RF, AS, CF}` | [Table 4.3](#table-43-existing-file) | |
| ? | 0 | `{ES, RF, RE, AS, CF}` | `{}` | `DoNothing` | The file cannot be examined, so it cannot be updated. |
| ? | 1 | `{RF, AS, CF}` | `{ES, RE}` | [Table 4.5](#table-45-unavailable-file) | |

#### Table 4.2. Missing File

```text
Fixed = {PF=0, PS=1}
Disabled = {EF, RK, RF, RS, RE, AS, CF}
Available = {ES}
```

| ES | Disables | Available | FileUpdateIntent | Reason |
| --- | --- | --- | --- | --- |
| 0 | `{}` | `{}` | `DoNothing` | There is no file to update. |
| 1 | `{}` | `{}` | `DoNothing` | There is no file to update. |

#### Table 4.3. Existing File

```text
Fixed = {PF=1, PS=1}
Disabled = {EF, RK, RS, RE}
Available = {ES, RF, AS, CF}
```

| ES | RF | Disables | Available | FileUpdateIntent | Reason |
| --- | --- | --- | --- | --- | --- |
| 0 | same | `{}` | `{AS, CF}` | [Table 4.4](#table-44-actual-indexed-state) | |
| 0 | different | `{AS, CF}` | `{}` | `ReadFile`, then [Post-Read Decision](#post-read-file-update-intent) | The index no longer describes the observed file state. |
| 1 | same | `{AS, CF}` | `{}` | `ReadFile`, then [Post-Read Decision](#post-read-file-update-intent) | An error state does not confirm the schema version or the observed file's relation to the current record. |
| 1 | different | `{AS, CF}` | `{}` | `ReadFile`, then [Post-Read Decision](#post-read-file-update-intent) | An error state does not confirm the schema version or the observed file's relation to the current record. |

#### Table 4.4. Actual Indexed State

```text
Fixed = {PF=1, PS=1, ES=0, RF=same}
Disabled = {EF, RK, RS, RE}
Available = {AS, CF}
```

| AS | CF | Disables | Available | FileUpdateIntent | Reason |
| --- | --- | --- | --- | --- | --- |
| 0 | 0 | `{}` | `{}` | `DoNothing` | Only a record's current file is updated. |
| 0 | 1 | `{}` | `{}` | `ReadFile`, then [Post-Read Decision](#post-read-file-update-intent) | The current file must be updated to the current schema. |
| 1 | 0 | `{}` | `{}` | `DoNothing` | The file already has the current schema version. |
| 1 | 1 | `{}` | `{}` | `DoNothing` | The file already has the current schema version. |

#### Table 4.5. Unavailable File

```text
Fixed = {PF=?, PS=1}
Disabled = {EF, RK, RF, RS, AS, CF}
Available = {ES, RE}
```

| ES | RE | Disables | Available | FileUpdateIntent | Reason |
| --- | --- | --- | --- | --- | --- |
| 0 | | `{RE}` | `{}` | `DoNothing` | The file cannot be examined, so it cannot be updated. |
| 1 | same | `{}` | `{}` | `DoNothing` | The file cannot be examined, so it cannot be updated. |
| 1 | different | `{}` | `{}` | `DoNothing` | The file cannot be examined, so it cannot be updated. |

### Post-Read File Update Intent

The post-read tree runs after a read attempt and determines `FileUpdateIntent` again from the new observation. It requires only data from the read result itself:

```text
M_post = {PF, EF, AS}
```

`PS`, `ES`, `RK`, `RF`, `RS`, and `RE` are not inputs to this tree and do not affect `FileUpdateIntent`. `CF` is also unavailable at this stage and will be calculated after executing `IndexDecision`.

#### Table 4.6. Presence

```text
Fixed = {}
Disabled = {}
Available = {PF, EF, AS}
```

| PF | Disables | Available | FileUpdateIntent | Reason |
| --- | --- | --- | --- | --- |
| 0 | `{EF, AS}` | `{}` | `DoNothing` | There is no file to update. |
| 1 | `{}` | `{EF, AS}` | [Table 4.7](#table-47-content-kind) | |
| ? | `{AS}` | `{}` | `DoNothing` | The file cannot be read, so it cannot be updated. |

`PF=?` fixes `EF=1`, as in the [Post-Read Decision](#post-read-decision).

#### Table 4.7. Content Kind

```text
Fixed = {PF=1}
Disabled = {}
Available = {EF, AS}
```

| EF | Disables | Available | FileUpdateIntent | Reason |
| --- | --- | --- | --- | --- |
| 0 | `{}` | `{AS}` | [Table 4.8](#table-48-actual-schema) | |
| 1 | `{AS}` | `{}` | `DoNothing` | Without a decoded record, the file cannot be written in the current format. |

#### Table 4.8. Actual Schema

```text
Fixed = {PF=1, EF=0}
Disabled = {}
Available = {AS}
```

| AS | Disables | Available | FileUpdateIntent | Reason |
| --- | --- | --- | --- | --- |
| 0 | `{}` | `{}` | `UpdateIfCurrentFile` | The successfully decoded file has an outdated schema version. |
| 1 | `{}` | `{}` | `DoNothing` | The file already has the current schema version. |

`UpdateIfCurrentFile` does not yet authorize a write. After executing `IndexDecision`, the intent is completed with the new `CF` value.

### File Update Decision

After executing `IndexDecision`, the index recalculates `CurrentFileName`. `FileUpdateIntent` can then be resolved into a final decision.

```text
M_update = {FileUpdateIntent, CF}
```

#### Table 4.9. Current File

```text
Fixed = {}
Disabled = {}
Available = {FileUpdateIntent, CF}
```

| FileUpdateIntent | CF | Disables | Available | FileUpdateDecision |
| --- | --- | --- | --- | --- |
| `DoNothing` | 0 | `{}` | `{}` | `DoNothing` |
| `DoNothing` | 1 | `{}` | `{}` | `DoNothing` |
| `UpdateIfCurrentFile` | 0 | `{}` | `{}` | `DoNothing` |
| `UpdateIfCurrentFile` | 1 | `{}` | `{}` | `UpdateFile` |

`FileUpdateIntent.ReadFile` cannot reach this table because it is consumed by the transition to the Post-Read Decision. A dormant file is not updated even when it has an outdated schema version. A successful write of the current file returns a new fingerprint, which must then be reflected in the index.

### Compact Decision Trees

#### Pre-Read Decision

```text
Pre-read inputs -> PF, PS, ES, RF, RE, AS, CF
├─ IndexDecision      -> Compact Pre-Read Decision Tree from Chapter 2
└─ FileUpdateIntent
   ├─ PF=0                                      -> DoNothing
   ├─ PF=?                                      -> DoNothing
   ├─ PF=1, PS=0                                -> ReadFile
   └─ PF=1, PS=1
      ├─ ES=0, RF=same
      │  ├─ AS=0, CF=1                         -> ReadFile
      │  └─ otherwise                          -> DoNothing
      └─ otherwise                             -> ReadFile

Go to Post-Read Decision when
IndexDecision=ReadFile OR FileUpdateIntent=ReadFile
```

#### Post-Read Decision

```text
Post-read observation -> PF, PS, EF, ES, RK, RF, RS, RE, AS
├─ IndexDecision inputs      -> PF, PS, EF, ES, RK, RF, RS, RE
│  └─ Compact Post-Read Decision Tree from Chapter 2
└─ FileUpdateIntent inputs   -> PF, EF, AS
   ├─ PF=0                 -> DoNothing
   ├─ PF=?                 -> DoNothing
   └─ PF=1
      ├─ EF=1             -> DoNothing
      └─ EF=0
         ├─ AS=0          -> UpdateIfCurrentFile
         └─ AS=1          -> DoNothing
```

#### File Update Decision

```text
File update inputs -> FileUpdateIntent, CF
├─ FileUpdateIntent=DoNothing                 -> DoNothing
└─ FileUpdateIntent=UpdateIfCurrentFile
   ├─ CF=0                                    -> DoNothing
   └─ CF=1                                    -> UpdateFile
```

## Chapter 5. Algorithm Implementation

This chapter combines the index decisions from Chapter 2, the retry decisions from Chapter 3, and the file update decisions from Chapter 4 into one reconciliation algorithm.

The pseudocode below includes the Chapter 4 flow and assumes that schema versioning is enabled. A production implementation must also support collections without versioning. When `CurrentSchemaVersion` is absent, it must omit all Chapter 4 logic: `FileUpdateIntent` and `FileUpdateDecision` are not calculated, and reconciliation executes only the index and retry decisions. The pseudocode intentionally remains unchanged because it describes the complete versioned algorithm rather than every implementation optimization.

### Full Algorithm Scheme

Given the model and decision tables from the previous chapters, the algorithm pseudocode looks like this:

```text
RetryDecision Reconcile(path)

    # Pass 1: no key locks. Decisions are discovered here, never executed.
    pass1 = Decide(path, readCache: none)

    if pass1.indexDecision is Skip AND pass1.fileUpdateIntent is DoNothing:
        return MakeRetryDecision(pass1.lastReadResult)       # hot path: nothing to do
    else
        requiredKeyLocks1 = GetRequiredKeyLocks(
            pass1.indexDecision,
            pass1.fileUpdateIntent)
        acquiredLocks = Acquire(requiredKeyLocks1)

        # Pass 2: the same two steps, now under the locks. Only these decisions may execute.
        pass2 = Decide(path, readCache: pass1.lastReadResult)

        if pass2.indexDecision is Skip AND pass2.fileUpdateIntent is DoNothing:
            return MakeRetryDecision(pass2.lastReadResult)
        else
            # Each part runs under the lock it needs, in the order given by the decision table.
            # The index goes first: it recalculates CurrentFileName for the file update.
            if acquiredLocks.Cover(pass2.indexDecision.IndexedKeyPart)
                Execute(pass2.indexDecision.IndexedKeyPart, path)

                if acquiredLocks.Cover(pass2.indexDecision.DiskKeyPart)
                    Execute(pass2.indexDecision.DiskKeyPart, path)

                    switch pass2.fileUpdateIntent
                    case UpdateIfCurrentFile:
                        currentFile = IsCurrentFile(pass2.lastReadResult.Key, path)
                        fileUpdateDecision = MakeFileUpdateDecision(
                            pass2.fileUpdateIntent,
                            currentFile)

                        switch fileUpdateDecision
                        case UpdateFile:
                            writeResult = UpdateFile(path, pass2.lastReadResult.Record)
                            ReconcileWriteResult(writeResult)
                            return MakeRetryDecision(writeResult)

                        case DoNothing:
                            return MakeRetryDecision(pass2.lastReadResult)

                    case DoNothing:
                        return MakeRetryDecision(pass2.lastReadResult)

                else
                    # The diskKey part is not covered: it waits for the next attempt.
                    return MakeRetryDecision(pass2.lastReadResult, keyLockMismatch: true)
            else
                return MakeRetryDecision(pass2.lastReadResult, keyLockMismatch: true)

DecisionPass Decide(path, readCache)
    fingerprint = GetFingerprint(path)
    state = GetState(path)

    decisions = MakePreReadDecisions(fingerprint, state)

    if decisions.indexDecision is ReadFile or
       decisions.fileUpdateIntent is ReadFile
        readResult = ResolveReadFile(path, readCache, fingerprint)
        decisions = MakePostReadDecisions(readResult, state)
        return DecisionPass(
            decisions.indexDecision,
            decisions.fileUpdateIntent,
            lastReadResult: readResult)
    else
        return DecisionPass(
            decisions.indexDecision,
            decisions.fileUpdateIntent,
            lastReadResult: readCache)

ReadResult ResolveReadFile(path, readCache, fingerprint)
    if readCache matches fingerprint
        return readCache
    else
        return ReadFile(path)
```

Here, `Reconcile` represents full reconciliation. The first pass discovers whether either the index or the file requires locked work and which keys that work may affect. The second pass confirms both decisions under those key locks. A pass is complete without locks only when its `IndexDecision` is `Skip` and its `FileUpdateIntent` is `DoNothing`.

`GetRequiredKeyLocks` returns the keys that must be locked to execute `IndexDecision` and `FileUpdateIntent`. For `IndexDecision` these are the keys of its parts. `FileUpdateIntent` can require a lock of its own, because a file may only be changed while its key is locked.

The nesting of the two lock checks is what implements the asymmetry described in [Chapter 3](#chapter-3-retry-decision). The `diskKey` part is unreachable without having executed the `indexedKey` part first, so a decision can stop after its `indexedKey` part but can never execute its `diskKey` part alone. Lock mismatch therefore never rolls back already safe work: the covered part stays applied, and `RetryWithMinBackoff` carries the rest to the next attempt.

After the second pass, the algorithm first executes both parts of `IndexDecision`. This establishes the current path-to-key relation and recalculates `CurrentFileName`. Only then does it resolve `UpdateIfCurrentFile` into a final `FileUpdateDecision`. A successful `UpdateFile` produces a new fingerprint and current physical schema version; `ReconcileWriteResult` immediately reflects that new file state in the index while the same key lock is still held.

`Decide` implements one complete decision pass. It collects the pre-read inputs and produces both `IndexDecision` and `FileUpdateIntent`. It crosses the read boundary when either decision requires `ReadFile`, then recalculates both decisions from the post-read observation. It carries the latest file observation of the pass: the fingerprint, the error, and the decoded record after a successful read. The second pass reuses a successful read of the first pass when the fingerprint still matches, and the retry decision inspects the error of the latest observation.

`ResolveReadFile` reads the file or returns the cached state.

`MakeRetryDecision` maps the latest file error and key lock state through the tables from Chapter 3.

### Implementation Architecture

The implementation should map the rulebook concepts to a small set of classes. The class names below describe roles. They are not final production names.

```text
FileReconciler
├─ DecisionMaker
├─ DecisionExecutor
└─ RetryDecisionMaker
```

`FileReconciler` implements the full reconciliation process described in Chapter 5. It owns the scenario flow: collecting observations, coordinating locks, calling the decision maker, and asking the executor to apply confirmed index and file update decisions.

`FileReconciler` should expose two reconciliation entry points:

| Entry point | Used by | Meaning |
| --- | --- | --- |
| Full reconciliation | File system event processing | Runs index reconciliation and file format update. |
| Partial reconciliation | User command processing after reading a file | Reconciles the already-read result with the index under the lock already held by the caller. It does not update the file format. |

`DecisionMaker` owns the pure index and file update decision tables from Chapters 2 and 4. It has no file system access, no index mutation access, no locks, and no retry logic. Its responsibility is limited to mapping already collected observations to decisions:

```text
MakePreReadDecisions(fingerprintObservation, indexedStateObservation)
    -> {IndexDecision, FileUpdateIntent}

MakePostReadDecisions(readObservation, indexedStateObservation)
    -> {IndexDecision, FileUpdateIntent}

MakeFileUpdateDecision(fileUpdateIntent, currentFile)
    -> FileUpdateDecision
```

`DecisionExecutor` executes one part at a time under the key lock that part requires. It does not choose when to read a file, when to acquire locks, or when to retry. `FileReconciler` gives it the `indexedKey` part, then the `diskKey` part, then the `FileUpdateDecision` when selected and reconciles a successful write result into the index:

| Decision kind | Part or decision | Executor action |
| --- | --- | --- |
| `IndexDecision` | empty part | Do not change the index. |
| `IndexDecision` | `Delete` | Remove the path from the indexed key. |
| `IndexDecision` | `UpsertRecord` | Add or refresh readable record state on the key read from the file. |
| `IndexDecision` | `UpdateError` | Update the indexed path to error state: the read error, or the fingerprint error when the pre-read decision found `PF=?`. |
| `FileUpdateDecision` | `DoNothing` | Do not change the file. |
| `FileUpdateDecision` | `UpdateFile` | Atomically write the decoded record in the current schema version format and reflect the successful write result in the index. |

`RetryDecisionMaker` owns the pure retry tables from Chapter 3. It has no file system access, no index mutation access, and no scheduling logic. Before each normal return, `FileReconciler` gives it the error of the latest file observation and the key lock mismatch state. The resulting retry decision is returned to the scheduler.
