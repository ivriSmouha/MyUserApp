using MyUserApp.Models;

namespace MyUserApp.ViewModels.Commands
{
    /// <summary>
    /// Moving or resizing a circle (any author, AI included) as one undoable step: the centre and radius before and
    /// after the drag. The author is not changed. An AI circle is marked as adjusted by the user, with the detector's
    /// position kept (R4-M2); undo takes the mark back with the move.
    /// </summary>
    public class ChangeAnnotationGeometryCommand : IUndoableCommand
    {
        private readonly AnnotationModel _annotation;
        private readonly (double X, double Y, double R) _before;
        private readonly (double X, double Y, double R) _after;
        private readonly string _adjustedBy;
        private readonly string _adjustedByBefore;
        private readonly AiPosition _aiOriginalBefore;

        /// <param name="adjustedBy">The user making the change (recorded on AI circles only).</param>
        public ChangeAnnotationGeometryCommand(AnnotationModel annotation, (double X, double Y, double R) before, (double X, double Y, double R) after,
                                               string? adjustedBy = null)
        {
            _annotation = annotation;
            _before = before;
            _after = after;
            _adjustedBy = adjustedBy;
            _adjustedByBefore = annotation.AdjustedBy;
            _aiOriginalBefore = annotation.AiOriginal;
        }

        public void Execute()
        {
            Apply(_after);
            if (_annotation.Author == AuthorType.AI && !string.IsNullOrEmpty(_adjustedBy))
            {
                _annotation.AiOriginal = _aiOriginalBefore ?? new AiPosition(_before.X, _before.Y, _before.R);
                _annotation.AdjustedBy = _adjustedBy;
            }
        }

        public void UnExecute()
        {
            Apply(_before);
            _annotation.AdjustedBy = _adjustedByBefore;
            _annotation.AiOriginal = _aiOriginalBefore;
        }

        private void Apply((double X, double Y, double R) g)
        {
            _annotation.CenterX = g.X;
            _annotation.CenterY = g.Y;
            _annotation.Radius = g.R;
        }
    }
}
