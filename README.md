# HopperWire

HopperWire is a Grasshopper component that keeps local connections clear and reduces the visual weight of long or awkward paths.

## Use

Place **Hopper Wire** from **Params > Util** on a Grasshopper canvas. Its inputs are:

| Input | Default | Effect |
| --- | ---: | --- |
| Faint Threshold | 800 | Longer wires become faint; connections at or below this length protect their input from ordinary hiding |
| Hidden Threshold | 1500 | Longer wires become hidden unless their input has a nearby connection |
| Spatial Grid Size | 200 | Cell size used to find crossing candidates |
| Auto Update | true | Update when the definition opens or this turns on; saving never updates |
| Refresh | false | Update for the current layout on a false-to-true transition |
| Debug | false | Include processing details in the Log output |

Settings apply to the whole document; if an input receives a list, only the first value is used. Lengths and grid sizes use canvas coordinates. Thresholds must be finite and nonnegative, Hidden must be at least Faint, and Grid must be positive.

## Display rules

Connections whose grips lie on opposite sides of **X = 0 or Y = 0** always become **hidden**, in either direction, regardless of length, connection count, or other rules. Crossing either axis is enough. A grip exactly on an axis does not count as crossing it.

Otherwise, HopperWire measures an approximate Bézier curve length between parameter grips. A length **above Hidden Threshold** hides the connection; a length **above Faint Threshold** faints it. Equality does not cross either threshold.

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

Each processing pass applies the display computed from the current layout and thresholds, including returning short, clear connections to Default. Manual display changes last until the next processing pass; HopperWire does not infer or preserve user preferences. Removing the component retains the last applied wire displays. All display changes from one Refresh form a single step in the Grasshopper undo stack. With Auto Update off, so do changes from editing the other inputs. Updates when a definition opens or the component is placed are not recorded. Neither is any update while there are steps left to redo, because recording it would clear them. The next pass recomputes displays after undo too.

HopperWire saves managed input IDs and their last applied displays with the component. Previously managed inputs that become disconnected reset to Default, including after reopening. They remain tracked while they exist so undo cannot leave a disconnected input stuck on an old style. Deleted inputs are dropped from the records. Older files are supported: connected inputs are recomputed on the next pass without a manual reset, and any saved original-setting preferences are ignored.

Use one unlocked HopperWire component per document. If several are unlocked, updates pause with a warning until the extras are locked or removed. This prevents components with different thresholds from overwriting each other's results. After resolving a conflict, use Refresh.

### When wires update

Wires update when:

- Refresh goes from false to true
- a threshold, the grid size, or Debug changes
- the definition opens or the component is placed, if Auto Update is on
- Auto Update is turned on, or a conflict between components has ended and this one next solves with it on

Moving, formatting, undoing layout edits, and saving do not update wires. Use Refresh after changing the layout, then save. HopperWire never saves the document or reacts to a save, so one save writes the file once. An update that changes anything marks the document as modified, including when it runs on opening.

### Upgrading from 0.7.2 or earlier

Auto Update used to check the layout after each save and then save again. It no longer does either. Existing definitions still load, and the input keeps its place, wires, and value. If you relied on saving to update wires, toggle Refresh before you save. Scripts and agents should do the same, then set Refresh back to false. With Auto Update off, opening a definition now never updates wires, even if it has custom thresholds or Refresh was saved as true.

## Build

Run `pwsh -File scripts/Check.ps1` to build the Release solution and run the wire geometry, layout, display-state, and plugin checks. The checks use .NET 8 and run without launching Rhino.

The plugin targets `net48`, `net7.0`, and `net7.0-windows` and produces a `.gha` for each framework. The project references the Grasshopper 8 NuGet package, so test the resulting plugin in the matching Rhino/Grasshopper environment before distributing it.

## Package

Run `pwsh -File scripts/Package.ps1` to build the Release `net7.0` plugin and generate a Rhino 8 package under `artifacts/yak/`. The script stages the plugin, root icon, and `yak/manifest.yml` in a fresh directory and checks that the project and manifest versions match. It uses Yak from your PATH or the standard Rhino 8 Windows installation; pass `-YakPath` for another installation. Use `-StageOnly` to prepare the files without Yak.

Generated plugins, icon copies, and packages stay out of source control. Download released packages from [GitHub releases](https://github.com/tsoumdoa/HopperWire/releases). The 0.4.0 and 0.5.0 packages remain in `yak/` as historical copies because their availability outside this repository has not been verified.
