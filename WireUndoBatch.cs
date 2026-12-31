using System;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Undo;
using Grasshopper.Kernel.Undo.Actions;

namespace HopperWire
{
    // One processing pass is one undo step, however many inputs it changes.
    internal sealed class WireUndoBatch
    {
        private GH_UndoRecord _record;

        // Call before changing the display: the action captures the current value.
        public void Capture(IGH_Param param)
        {
            if (_record == null) _record = new GH_UndoRecord("Set Wire Display");
            _record.AddAction(new GH_WireDisplayAction(param));
        }

        public void Push(Action<GH_UndoRecord> push)
        {
            var record = _record;
            _record = null;
            if (record != null) push(record);
        }
    }
}
