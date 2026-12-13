# ADR-0001: Node model for incremental layout

**Related:** [#466](https://github.com/RazorConsole/RazorConsole/issues/466), [#396](https://github.com/RazorConsole/RazorConsole/issues/396), [#216](https://github.com/RazorConsole/RazorConsole/issues/216), [#272](https://github.com/RazorConsole/RazorConsole/issues/272), [rendering process](../rendering-process.md)

## 1. Summary

**Decision:** option E, a retained DOM with a widget tree composed from the widget subtrees that its nodes own.

**Reason:** it makes translation and measuring follow the size of the change, and it keeps nodes and widgets as separate concepts, because they do not map 1:1.

## 2. Problem

**Current situation:** Blazor sends render tree edits to `ConsoleRenderer`, which applies them to a `VNode` tree (the DOM). Each render then clones the whole tree without `Component`/`Region` nodes. When the frame is painted, [`WidgetTranslationContext`](../../src/RazorConsole.Core/Layout/WidgetTranslationContext.cs) builds a new `Widget` tree from the clone, and [`LayoutEngine`](../../src/RazorConsole.Core/Layout/LayoutEngine.cs) measures, arranges and paints all of it.

**Problem:** the cost grows with the size of the tree, not with the size of the change.

**Constraints:**

- Razor components, HTML elements and string attributes keep working.
- Custom widgets stay possible.
- Layout runs only for frames that are painted ([#515](https://github.com/RazorConsole/RazorConsole/pull/515)).
- Breaking public API is acceptable before 1.0.

## 3. Decision drivers

1. Frames are the same as with a full layout.
2. The cost of a change follows its size.
3. The model can host typed properties (#396) next to string attributes.
4. Simplicity and a migration that never leaves components broken.

## 4. Options

### Option A: Keep the current pipeline

**Approach:** no change.

**How it works:** clone, translate and lay out the whole tree.

### Option B: A document-like DOM with full relayout

**Approach:** proposed in [#466](https://github.com/RazorConsole/RazorConsole/issues/466): one `VDom`, like `document` in a browser, mutated by Blazor's edits, with no diffing and no dirty flags.

**How it works:** no clone; every frame still translates and lays out the whole DOM.

The proposal argues that dirty flags are not needed because Blazor already reports changes. Blazor reports which **nodes** changed, not which **layouts** are affected: the size of an ancestor depends on its descendants. Reusing a layout therefore needs marks that reach the root. A `VDom` with such marks and a cache is option C or E.

### Option C: Retained DOM, immutable widgets reused

**Approach:** each DOM node keeps its widget. A change creates new widgets for the node and its ancestors.

**How it works:** unchanged subtrees keep their widgets and measured sizes. `Widget` stays immutable.

### Option D: The node is the widget

**Approach:** the plan in the #466 description: merge `VNode` and `Widget` into one mutable tree.

**How it works:** Blazor's edits set widget properties directly; there is no translation step.

### Option E: Retained DOM with a composed widget tree

**Approach:** the DOM is the only source of truth, and each node owns at most one widget subtree. The widget tree is composed from these subtrees, as a browser builds its layout tree from the DOM. It is not diffed or edited on its own.

**How it works:** an edit marks the node and its ancestors dirty. Only dirty nodes are translated; the result is copied into the previous widget when the type allows it, otherwise it replaces the widget. The subtrees of unchanged children are plugged in as they are, and a clean widget measured with the same constraints returns its size. Layout and paint walk only the widget tree, through `Widget.Children`. Translation stays on the frame thread, as on `main` ([#515](https://github.com/RazorConsole/RazorConsole/pull/515)).

```mermaid
flowchart LR
    B[Blazor edits] --> D[DOM: mark node and ancestors]
    D --> T[Translate dirty nodes only]
    T --> W[Retained widgets: update in place]
    W --> L[Measure and arrange dirty subtrees]
    L --> P[Paint everything]
```

`Component`/`Region` nodes, and nodes whose content the parent reads itself, own no widget. A scrolling `Box` adds a wrapper widget inside its subtree. The widget tree therefore has a different shape from the DOM.

## 5. Evidence and trade-offs

### Spike

The [spike branch](https://github.com/TeseySTD/RazorConsole/tree/spike/retained-tree-466) implements E behind `RAZORCONSOLE_RETAINED_TREE=1`; it is evidence for this ADR and is not meant to be merged. The value `snapshot` keeps only the shared DOM snapshot and translates and lays out everything, which approximates B.

Drawn FPS, median of 5 runs of 8 s, `examples/FpsBenchmark`, .NET 10, Windows 11, `--size 120x40`, spike based on `61c9e33` (before [#525](https://github.com/RazorConsole/RazorConsole/pull/525); the branch was rebased later). `tree` has N panels with M rows; in each frame the header of every panel changes, or of one panel with `--dirty 1`.

| Scenario | A | ≈B | E | E / A |
| --- | --- | --- | --- | --- |
| `tree` 20 panels, 1 row | 555 | 599 | 715 | 1.3 |
| `tree` 100, 1 row | 134 | 151 | 213 | 1.6 |
| `tree` 20, 20 rows | 51 | 91 | 184 | 3.6 |
| `tree` 100, 20 rows | 9.5 | 13.9 | 27.3 | 2.9 |
| `tree` 100, 1 row, `--dirty 1` | 191 | 277 | 482 | 2.5 |
| `tree` 100, 20 rows, `--dirty 1` | 10.6 | 15.0 | 33.0 | 3.1 |
| `flat` (everything changes) | 1932 | 1904 | 1861 | 1.0 |
| `markdown` (scrolls) | 346 | 456 | 655 | 1.9 |

The first version of the spike only reused widgets and measured sizes. Its time per frame by phase showed that walks over the whole tree were left, `tree` 100 panels, 20 rows, `--dirty 1`, one run of 10 s with temporary stopwatch instrumentation (not committed):

| Phase | A, ms | E, ms |
| --- | --- | --- |
| Snapshot clone | 56.1 | 0.8 |
| Translate | 40.9 | 0.7 |
| Layout call (measure, arrange, layout boxes) | 18.9 | 5.6 |
| Layout infos and parent ids | 8.1 | 4.7 |
| Layout accessor update | 19.2 | 13.6 |
| Hook id walk | 1.4 | 1.7 |
| Paint | 6.4 | 5.0 |

The spike then removed those walks: the layout boxes, layout infos, parent ids, layout accessor and hook ids are built when something reads them; focus and paint skip unchanged or collapsed subtrees. On `tree` 100/20 with `--dirty 1` this took E from 21 to 33 FPS (separate benchmark sessions).

### Statements

| Type | Applies to | Statement | Evidence / How to validate | Impact |
| --- | --- | --- | --- | --- |
| Fact | E | In the first version, clone and translate drop from 97 ms to 1.5 ms when one panel of 100 changes. | Phase table | + Driver 2 |
| Fact | B | Removing the clone alone gives 1.1–1.8 times the FPS of A in `tree`; E gives 1.3–3.6. | Benchmark table (B is approximated) | / |
| Fact | E | Lazy lookups make a reader wait for the layout lock, and an older frame that was never read has no layout once a later one is laid out. | [`FrameLayouter`](https://github.com/TeseySTD/RazorConsole/blob/6e992b4a9b3bc8bc1a65d473c2d340293e9d033f/src/RazorConsole.Core/Rendering/FrameLayouter.cs), [`VNodeLayoutAccessor.Materialize`](https://github.com/TeseySTD/RazorConsole/blob/6e992b4a9b3bc8bc1a65d473c2d340293e9d033f/src/RazorConsole.Core/Vdom/VNodeLayoutAccessor.cs) | - Driver 4 |
| Fact | * | With E on `tree` 100/20, most of the remaining active thread time is Blazor re-rendering the components (about 65%) and turning every snapshot into an HTML string that nothing read (about 29%); both include GC pauses. [#525](https://github.com/RazorConsole/RazorConsole/pull/525) has since removed the HTML string ([#526](https://github.com/RazorConsole/RazorConsole/issues/526)), so A and E are both faster on current `main` than in the table above. Paint is about 4%, translate and layout are below 1.5%. | `dotnet-trace` sampling, one 12 s window with `--dirty 1`, before #525 | / The node model cannot remove these costs |
| Fact | E | Frames match a full layout after text, keyed reorder, insert, remove, class, scroll offset, absolute overlay, collapsed content and child component changes. | [`RetainedTreeTests`](https://github.com/TeseySTD/RazorConsole/blob/6e992b4a9b3bc8bc1a65d473c2d340293e9d033f/src/RazorConsole.Tests/Rendering/RetainedTreeTests.cs) | + Driver 1 |
| Fact | E | The existing tests pass with the flag on. | `RAZORCONSOLE_RETAINED_TREE=1 dotnet test src/RazorConsole.Tests` on the spike branch | + Driver 1 |
| Fact | E | Reuse needs extra rules: a subtree with a scroll viewport or an absolute widget is always arranged; a subtree with an animation is always translated; custom translators turn reuse off. | [`Widget`](https://github.com/TeseySTD/RazorConsole/blob/6e992b4a9b3bc8bc1a65d473c2d340293e9d033f/src/RazorConsole.Core/Layout/Widget.cs), [`WidgetTranslationContext`](https://github.com/TeseySTD/RazorConsole/blob/6e992b4a9b3bc8bc1a65d473c2d340293e9d033f/src/RazorConsole.Core/Layout/WidgetTranslationContext.cs) | - Driver 4: a wrong rule shows a stale frame |
| Fact | C, E | Only the last `Measure` call of a widget can be cached, because measuring sets state that arrange reads. A scrolling `BoxWidget` with a visible scrollbar measures its content at two widths, so both passes miss the cache on every frame; the migration must avoid the first pass when the content and the scrollbar settings have not changed. | [`Widget.Measure`](https://github.com/TeseySTD/RazorConsole/blob/6e992b4a9b3bc8bc1a65d473c2d340293e9d033f/src/RazorConsole.Core/Layout/Widget.cs), `BoxWidget.MeasureScrollbarColumn`. An approximate fix on the spike raised drawn FPS in `FpsBenchmark --mode list --items 8000 --size 120x40` from 1.6–2.8 to 45–70 (runs varied a lot); it keeps the scrollbar in some cases where the current code hides it, so it is not the fix to merge. | - Driver 2 |
| Fact | C, E | The dirty path still allocates: the spike translates a new widget and copies it into the old one. | [`Widget.TryUpdate`](https://github.com/TeseySTD/RazorConsole/blob/6e992b4a9b3bc8bc1a65d473c2d340293e9d033f/src/RazorConsole.Core/Layout/Widget.cs) | / The spike does not show a speed difference between C and E |
| Fact | D | One DOM node can need several widgets (a scrolling `Box`) or none (a component). | `WidgetTranslationContext.ComposeChildren` | - Driver 4: D needs special nodes for both |
| Assumption | C, D | C, D and E have about the same frame cost. | Prototype C or D and run the same scenarios | / |
| Assumption | E | Keeping widgets does not raise memory use in a way that matters. | Compare the working set on `tree` 100/20 | - |
| Assumption | E | Spectre leaves and tables stay correct when reused. | Add them to `RetainedTreeTests` | - Driver 1 |
| Assumption | E | A custom widget that changes by itself will need a public way to invalidate its layout. | Design it with the migration | - API surface |

### Threading

The DOM is changed only on the renderer dispatcher. Unchanged subtrees share their immutable snapshot nodes between renders, so the frame loop never reads the live DOM and the dispatcher takes no new lock. Retained widgets are laid out and painted under the existing `FrameLayouter` lock. Painting an older snapshot (diagnostics) lays it out again.

### No second diff

Blazor already diffs the render trees, so RazorConsole should not diff them again. Before the spike, the live display compared every new snapshot with the previous one ([`VdomDiffService.HasChanges`](../../src/RazorConsole.Core/Vdom/VdomDiffService.cs), a walk over both trees) only to decide whether to repaint. The spike replaces it with a tree version that the renderer moves when a render batch has edits or disposed components ([`ConsoleRenderer.UpdateDisplayAsync`](https://github.com/TeseySTD/RazorConsole/blob/6e992b4a9b3bc8bc1a65d473c2d340293e9d033f/src/RazorConsole.Core/Rendering/ConsoleRenderer.cs)); this is independent of the option chosen. `VdomDiffService` and `VdomComparer` (public) are then unused in production and can be removed.

Dirty marks are not a diff: they are set from Blazor's edits and only add what Blazor cannot know, which layouts an edit affects.

### Typed properties

In E, the DOM node is where values are stored (string attributes today, `object` values later), and translation is the one place that reads them, only when the node changes. The storage itself is a follow-up ADR.

The spike still translates a whole dirty node again and copies every property into the old widget (`Widget.TryUpdate`), even when one attribute changed, because translators read all string attributes of a `VNode`. With typed properties, an attribute edit can set the one widget property it maps to, through a registry of tags and properties. That ADR should remove the full translation of dirty nodes.

## 6. Decision

**Selected:** option E.

**Why:**

- A and B keep translation and layout proportional to the tree.
- D merges two structures that do not map 1:1.
- C and E meet drivers 1–3 in a similar way. E is proposed because widgets keep their identity, which can hold state and caches (for example for scroll virtualization after 1.0). C is simpler and safer, because an immutable widget cannot be half updated.
- E, like C, does not follow the "merge `VNode` and `Widget`" title of #466; it keeps the goal, incremental layout.

**Out of scope:** storage of typed properties, painting only changed regions, and virtualization of content outside the viewport (#461).
