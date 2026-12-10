using MyUserApp.Models;

namespace MyUserApp.ViewModels.Commands
{
    /// <summary>
    /// Moving or resizing a circle (any author, AI included) as one undoable step: the centre and radius before and
    /// after the drag. The author is not changed.
    /// </summary>
    public class ChangeAnnotationGeometryCommand : IUndoableCommand
    {
        private readonly AnnotationModel _annotation;
        private readonly (double X, double Y, double R) _before;
        private readonly (double X, double Y, double R) _after;

        public ChangeAnnotationGeometryCommand(AnnotationModel annotation, (double X, double Y, double R) before, (double X, double Y, double R) after)
        {
            _annotation = annotation;
            _before = before;
            _after = after;
        }

        public void Execute() => Apply(_after);

        public void UnExecute() => Apply(_before);

        private void Apply((double X, double Y, double R) g)
        {
            _annotation.CenterX = g.X;
            _annotation.CenterY = g.Y;
            _annotation.Radius = g.R;
        }
    }
}
