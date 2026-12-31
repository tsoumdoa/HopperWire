# HopperWire

HopperWire is a Grasshopper component that keeps local connections clear and reduces the visual weight of long or awkward paths.

## Use

Place **Hopper Wire** from **Params > Util** on a Grasshopper canvas. Its inputs are:

| Input | Default | Effect |
| --- | ---: | --- |
| Faint Threshold | 800 | Longer wires become faint; connections at or below this length protect their input from ordinary hiding |
| Hidden Threshold | 1500 | Longer wires become hidden unless their input has a nearby connection |
| Spatial Grid Size | 200 | Cell size used to find crossing candidates |
| Auto Update | true | Update wires after each save, and save once more if they changed |
| Refresh | false | Update wires now, without saving, on a false-to-true transition |
| Debug | false | Include processing details in the Log output |

Settings apply to the whole document; if an input receives a list, only the first value is used. Lengths and grid sizes use canvas coordinates. Thresholds must be finite and nonnegative, Hidden must be at least Faint, and Grid must be positive.

## Display rules

Connections whose grips lie on opposite sides of **X = 0 or Y = 0** always become **hidden**, in either direction, regardless of length, connection count, or other rules. Crossing either axis is enough. A grip exactly on an axis does not count as crossing it.

Otherwise, HopperWire measures an approximate BÃ©zier curve length between parameter grips. A length **above Hidden Threshold** hides the connection; a length **above Faint Threshold** faints it. Equality does not cross either threshold.

Connection count uses the larger of the source output's outgoing count and the target input's incoming count. **Above 3 connections** makes the wire at least faint. **Above 8 connections** hides it only when its length is also above Faint Threshold. At or below Faint Threshold, connection count can only make a wire faint, however many connections share the port.

At or below Faint Threshold, any of these layout conditions makes a connection faint:

- It crosses another distinct wire and is the more vertical of the two. Equal-angle crossings and shared source or target endpoints are ignored.
- It enters or leaves an explicit Grasshopper group, or connects objects in groups with no shared membership. Connections between two ungrouped objects, or within any shared group, keep their other computed style.
- Its source output grip lies to the right of its target input grip, creating a backward path.
- Its sampled curve passes through the interior of an unrelated component's bounds. Touching an edge does not count.

Group, backward, and through-component rules apply only to inputs with one source. Grasshopper has one display setting per target parameter, even if several sources connect to it, so HopperWire combines their results as follows:

- If any incoming connection crosses a coordinate axis, the entire input becomes **hidden**.
- Otherwise, if any incoming connection is at or below Faint Threshold, the input stays visible: an otherwise-hidden result is capped at **faint**, including when another incoming wire is distant or a port has more than 8 connections.
- Otherwise, the most restrictive result wins: **hidden > faint > default**.

Crossing and curve measurements are approximate.

Each processing pass applies the display computed from the current layout and thresholds, including returning short, clear connections to Default. Manual display changes last until the next processing pass; HopperWire does not infer or preserve user preferences. Removing the component retains the last applied wire displays. All display changes from one Refresh form a single step in the Grasshopper undo stack. With Auto Update off, so do changes from editing the settings inputs. Other updates, including those after a save, are not recorded. Neither is any update while there are steps left to redo, because recording it would clear them. The next pass recomputes displays after undo too.

HopperWire saves managed input IDs and their last applied displays with the component. Previously managed inputs that become disconnected reset to Default, including after reopening. They remain tracked while they exist so undo cannot leave a disconnected input stuck on an old style. Deleted inputs are dropped from the records. Older files are supported: connected inputs are recomputed on the next pass without a manual reset, and any saved original-setting preferences are ignored.

Use one unlocked HopperWire component per document. If several are unlocked, updates pause with a warning until the extras are locked or removed. This prevents components with different thresholds from overwriting each other's results. After resolving a conflict, save or use Refresh.

### When wires update

With Auto Update on, just save. Grasshopper has no event before a save, so HopperWire checks the layout as soon as Rhino is idle afterwards. If wires or its records changed, it saves the same file once more, leaving the document unmodified. This also works when the document was already unmodified, such as after an undo.

HopperWire skips that check if the document was edited, objects moved, or its undo history changed right after the save; your next save catches up. If the saved file's timestamp or length changes before idle, HopperWire skips the update. If something changes the document or its file during the update, an object cannot be serialized, or the second save fails, the document stays marked as modified and the component shows an error.

Wires also update when Refresh goes from false to true, when a threshold, the grid size, or Debug changes, when Auto Update is turned on, and when a new component is placed with it on. These mark the document as modified if anything changed and do not save.

Moving objects and opening a definition never update wires, so opening never marks a definition as modified.

Known limits:

- If you save and close straight away, or choose Save when closing, the file keeps its previous wire displays. They update the next time you save it.
- Saving a clean document raises no change event. Before a second write, HopperWire then compares the original saved archive with the file on disk. If it cannot verify the match, the wire changes stay unsaved and the component reports an error. Avoid concurrent writes. The check and Grasshopper’s save are separate operations.
- If a HopperCode transaction is active on this document at idle, HopperWire skips the update until the next save. With older HopperCode versions that do not signal active transactions, wait for idle before starting another transaction or a wire update may end it. Turn Auto Update off and toggle Refresh before saving to get exactly one write.

## Build

Run `pwsh -File scripts/Check.ps1` to build the Release solution and run the wire geometry, layout, display-state, undo, and save checks. The checks use .NET 8 and run without launching Rhino.

The plugin targets `net48`, `net7.0`, and `net7.0-windows` and produces a `.gha` for each framework. The project references the Grasshopper 8 NuGet package, so test the resulting plugin in the matching Rhino/Grasshopper environment before distributing it.

## Package

Run `pwsh -File scripts/Package.ps1` to build the Release `net7.0` plugin and generate a Rhino 8 package under `artifacts/yak/`. The script stages the plugin, root icon, and `yak/manifest.yml` in a fresh directory and checks that the project and manifest versions match. It uses Yak from your PATH or the standard Rhino 8 Windows installation; pass `-YakPath` for another installation. Use `-StageOnly` to prepare the files without Yak.

Generated plugins, icon copies, and packages stay out of source control. Download released packages from [GitHub releases](https://github.com/tsoumdoa/HopperWire/releases). The 0.4.0 and 0.5.0 packages remain in `yak/` as historical copies because their availability outside this repository has not been verified.
