using System.Collections.Generic;

namespace Anaquel
{
    /// <summary>Duplicate finder: groups the indexed files by the SHA-256 already stored in the Lucene indexes.</summary>
    public partial class MainWindow
    {
        DuplicatesWindow _duplicates;

        void OpenDuplicates()
        {
            if (_duplicates != null) { _duplicates.Activate(); return; }
            _duplicates = new DuplicatesWindow(_config, _index, removed => { if (removed.Count > 0) _ = IndexAfterTransferAsync(removed, true); }) { Owner = this };
            _duplicates.Closed += (_, __) => _duplicates = null;
            _duplicates.Show();
        }
    }
}
