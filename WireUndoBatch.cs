using System;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Undo;

namespace HopperWire
{
    // One processing pass is one undo step, however many inputs it changes.
    internal sealed class WireUndoBatch
    {
        private GH_UndoRecord _record;

        // Call before changing the display.
        public void Capture(IGH_Param param, GH_ParamWireDisplay after)
        {
            if (_record == null) _record = new GH_UndoRecord("Set Wire Display");
            _record.AddAction(new SetDisplayAction(param, after));
        }

        public void Push(Action<GH_UndoRecord> push)
        {
            var record = _record;
            _record = null;
            if (record != null) push(record);
        }

        // Grasshopper's GH_WireDisplayAction swaps with the current display. Redoing a Refresh toggle
        // updates wires before this action is redone, and a swap would then lose the original value.
        private sealed class SetDisplayAction : GH_ObjectUndoAction
        {
            private readonly GH_ParamWireDisplay _before, _after;

            public SetDisplayAction(IGH_Param param, GH_ParamWireDisplay after) : base(param.InstanceGuid)
            {
                _before = param.WireDisplay;
                _after = after;
            }

            private static void ApplyDisplay(GH_Document doc, IGH_DocumentObject obj, GH_ParamWireDisplay display)
            {
                if (!(obj is IGH_Param param) || param.WireDisplay == display) return;
                param.WireDisplay = display;
                doc?.Modified();
            }

            protected override void Object_Undo(GH_Document doc, IGH_DocumentObject obj)
            {
                ApplyDisplay(doc, obj, _before);
            }

            protected override void Object_Redo(GH_Document doc, IGH_DocumentObject obj)
            {
                ApplyDisplay(doc, obj, _after);
            }
        }
    }
}
