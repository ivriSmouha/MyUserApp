using MyUserApp.Models;
using System.Collections.ObjectModel;

namespace MyUserApp.ViewModels.Commands
{
    /// <summary>
    /// Replaces the AI circles of one image with a new detection result as a single undo step (a re-run of the
    /// detector does not pile up duplicate circles). AI circles the inspector moved or resized are the inspector's
    /// decision and are kept; a new alarm whose centre falls inside a kept circle is not added again (R4-M1).
    /// </summary>
    public class ReplaceAiAnnotationsCommand : IUndoableCommand
    {
        private readonly ObservableCollection<AnnotationModel> _collection;
        private readonly List<AnnotationModel> _removed;
        private readonly List<AnnotationModel> _added;

        /// <param name="aspect">Picture height / width (relative Y and radius use different units).</param>
        public ReplaceAiAnnotationsCommand(ObservableCollection<AnnotationModel> collection, IEnumerable<AnnotationModel> newAiAnnotations,
                                           double aspect = 1.0)
        {
            _collection = collection;
            var ai = collection.Where(a => a.Author == AuthorType.AI).ToList();
            var kept = ai.Where(a => a.AdjustedBy != null).ToList();
            _removed = ai.Where(a => a.AdjustedBy == null).ToList();
            _added = newAiAnnotations.Where(n => !kept.Any(k => Inside(n, k, aspect))).ToList();
            KeptCount = kept.Count;
        }

        /// <summary>The number of new AI circles and of adjusted ones kept.</summary>
        public int AddedCount => _added.Count;
        public int KeptCount { get; }

        private static bool Inside(AnnotationModel alarm, AnnotationModel kept, double aspect)
        {
            double dx = alarm.CenterX - kept.CenterX;
            double dy = (alarm.CenterY - kept.CenterY) * aspect;     // in widths, like Radius
            return dx * dx + dy * dy < kept.Radius * kept.Radius;
        }

        public bool ChangesSomething => _removed.Count > 0 || _added.Count > 0;

        public void Execute()
        {
            foreach (var a in _removed) _collection.Remove(a);
            foreach (var a in _added) _collection.Add(a);
        }

        public void UnExecute()
        {
            foreach (var a in _added) _collection.Remove(a);
            foreach (var a in _removed) _collection.Add(a);
        }
    }
}
