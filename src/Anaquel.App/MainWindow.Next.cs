using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace Anaquel
{
    /// <summary>"Move and next": after moving something away, the item that followed it becomes the selection (and the preview).</summary>
    public partial class MainWindow
    {
        sealed class AdvancePlan
        {
            public bool FromResults;
            public int ResultsIndex;
            public int FocusIndex;   // index of the focused item in the file list
            public int CountBefore;  // items in the view before the move
            public int MovedCount;
        }

        /// <summary>Taken before the move, while the moved items are still where the user sees them.</summary>
        AdvancePlan PlanAdvance(System.Collections.Generic.List<string> sources)
        {
            if (ResultsPanel.Visibility == Visibility.Visible)
            {
                var index = Results.SelectedItems.Cast<object>().Select(o => Results.Items.IndexOf(o)).DefaultIfEmpty(-1).Max();
                return new AdvancePlan { FromResults = true, ResultsIndex = index };
            }

            if (ListHost.Visibility != Visibility.Visible) return null;
            var focus = _list.FocusedIndex;
            var count = _list.ItemCount;
            if (focus < 0) return null;
            return new AdvancePlan { FocusIndex = focus, CountBefore = count, MovedCount = sources.Count };
        }

        async Task AdvanceAsync(AdvancePlan plan)
        {
            if (plan == null) return;
            if (plan.FromResults) { AdvanceInResults(plan); return; }

            // The list reads the folder again now that the items are gone; the one that followed them sits where the first one was
            await _list.RefreshAsync();
            if (_list.ItemCount <= 0 || ListHost.Visibility != Visibility.Visible) return; // the folder is now empty

            // The focused item is the last one clicked; for a range it is the end, so step back to the start of the moved block
            var index = Math.Max(0, plan.FocusIndex - (plan.MovedCount - 1));
            _list.SelectIndex(index); // past the end: the last remaining item
        }

        void AdvanceInResults(AdvancePlan plan)
        {
            var items = Results.Items.Cast<HitItem>().ToList(); // already refreshed: the moved ones now show as missing
            var next = items.Select((item, i) => new { item, i }).FirstOrDefault(x => x.i > plan.ResultsIndex && !x.item.Missing)
                       ?? items.Select((item, i) => new { item, i }).LastOrDefault(x => x.i < plan.ResultsIndex && !x.item.Missing);
            if (next == null) return;
            Results.SelectedIndex = next.i;
            Results.ScrollIntoView(Results.SelectedItem);
        }
    }
}
