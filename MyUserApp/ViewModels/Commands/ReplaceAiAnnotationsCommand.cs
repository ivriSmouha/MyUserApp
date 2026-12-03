using MyUserApp.Models;
using System.Collections.ObjectModel;

namespace MyUserApp.ViewModels.Commands
{
    /// <summary>
    /// Replaces the AI circles of one image with a new detection result as a single undo step
    /// (a re-run of the detector does not pile up duplicate circles).
    /// </summary>
    public class ReplaceAiAnnotationsCommand : IUndoableCommand
    {
        private readonly ObservableCollection<AnnotationModel> _collection;
        private readonly List<AnnotationModel> _removed;
        private readonly List<AnnotationModel> _added;

        public ReplaceAiAnnotationsCommand(ObservableCollection<AnnotationModel> collection, IEnumerable<AnnotationModel> newAiAnnotations)
        {
            _collection = collection;
            _removed = collection.Where(a => a.Author == AuthorType.AI).ToList();
            _added = newAiAnnotations.ToList();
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
