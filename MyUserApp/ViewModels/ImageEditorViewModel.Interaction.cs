using Microsoft.Win32;
using MyUserApp.Fod;
using MyUserApp.Models;
using MyUserApp.Services;
using MyUserApp.ViewModels.Commands;
using SkiaSharp;
using System.Collections.ObjectModel;
using System.IO;
using System.Diagnostics; // לפתיחת הקובץ במחשב
using System.Windows;
using FellowOakDicom;
using MyUserApp.DicomAnnotations;

using System.Windows.Input; // Added for Cursor support

namespace MyUserApp.ViewModels
{
    /// <summary>Drawing the picture and its circles, pointer interaction (draw, move, resize), zoom, pan and rotation.</summary>
    public partial class ImageEditorViewModel
    {
        /// <summary>
        /// Main drawing method called by the SkiaSharp canvas view to render the scene.
        /// </summary>
        public void Draw(SKSurface surface, SKImageInfo info)
        {
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Black);
            if (_currentBitmap == null) return;

            if (_lastCanvasInfo.Width != info.Width || _lastCanvasInfo.Height != info.Height)
            {
                _lastCanvasInfo = info;
                FitImageToView();
            }

            canvas.Save();
            canvas.Translate(info.Width / 2f, info.Height / 2f);
            canvas.Translate(_panOffset.X, _panOffset.Y);
            canvas.RotateDegrees(_rotationDegrees);
            canvas.Scale(_zoomScale);

            // R2-M8 / L4: one colour filter until brightness or contrast change (not a new native object per repaint)
            if (_filterKey != (BrightnessValue, ContrastValue))
            {
                _filter?.Dispose();
                _filter = PictureRenderer.CreateColorFilter(BrightnessValue, ContrastValue);
                _filterKey = (BrightnessValue, ContrastValue);
            }
            using (var bitmapPaint = new SKPaint { ColorFilter = _filter })
            {
                canvas.DrawBitmap(_currentBitmap, -_currentBitmap.Width / 2f, -_currentBitmap.Height / 2f, bitmapPaint);
            }

            using (var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke })
            {
                var annotationsToDraw = (CurrentAnnotations ?? Enumerable.Empty<AnnotationModel>()).Where(ShouldShowAnnotation).ToList();
                if (_previewAnnotation != null)
                {
                    annotationsToDraw.Add(_previewAnnotation);
                }

                // R4-M6: the file's own circles first (underneath), thin and in the colour stored with them
                paint.PathEffect = null;
                foreach (var e in _fileCircles)
                {
                    paint.Color = ParseRgb(e.Color);
                    paint.StrokeWidth = 1.5f / _zoomScale;
                    canvas.DrawOval((float)(e.Cx - _currentBitmap.Width / 2.0), (float)(e.Cy - _currentBitmap.Height / 2.0),
                                    (float)e.Rx, (float)e.Ry, paint);
                }

                foreach (var annotation in annotationsToDraw)
                {
                    bool isPreview = annotation == _previewAnnotation;
                    paint.Color = isPreview ? SKColors.White : GetAnnotationSKColor(annotation);
                    paint.StrokeWidth = isPreview || annotation.IsSelected ? (4 / _zoomScale) : (2 / _zoomScale);
                    paint.PathEffect?.Dispose();
                    paint.PathEffect = isPreview ? SKPathEffect.CreateDash(new float[] { 10 / _zoomScale, 10 / _zoomScale }, 0)
                                     : annotation.AdjustedBy != null ? SKPathEffect.CreateDash(new float[] { 12 / _zoomScale, 5 / _zoomScale }, 0)   // R4-M2: an adjusted AI circle
                                     : null;

                    float circleX = (float)((annotation.CenterX - 0.5) * _currentBitmap.Width);
                    float circleY = (float)((annotation.CenterY - 0.5) * _currentBitmap.Height);
                    float circleR = (float)(annotation.Radius * _currentBitmap.Width);
                    canvas.DrawOval(circleX, circleY, circleR, circleR, paint);
                }
            }
            canvas.Restore();
        }

        /// <summary>
        /// Initiates a drawing or selection action based on user input.
        /// </summary>
        public void StartInteraction(float x, float y, bool isRightClick)
        {
            // שמירת נקודת ההתחלה של האינטראקציה (במונחי מסך)
            _interactionStartPoint = new SKPoint(x, y);

            if (isRightClick)
            {
                // --- מצב גרירה (Panning) ---
                _currentMode = InteractionMode.Panning;
                _panStartOffset = _panOffset; // שמירת האופסט הנוכחי כבסיס לגרירה
                CurrentCanvasCursor = _panCursor;
            }
            else
            {
                // --- מצב ציור/בחירה (לחיצה שמאלית) ---
                // כאן אנחנו משתמשים בלוגיקה שכבר קיימת אצלך ב-StartDrawing המקורי

                SKPoint? imagePoint = ScreenToImageCoordinates(new SKPoint(x, y));

                if (imagePoint == null || imagePoint.Value.X < 0 || imagePoint.Value.X > 1 || imagePoint.Value.Y < 0 || imagePoint.Value.Y > 1)
                {
                    _currentMode = InteractionMode.None;
                    return;
                }

                // בדיקה אם לחצו על עיגול קיים
                AnnotationModel clickedAnnotation = CheckForAnnotationHit(imagePoint.Value);

                if (clickedAnnotation != null)
                {
                    // אם זה שייך לתפקיד השני - מאפשר לצייר עיגול בתוכו (Nesting)
                    bool isNestablePair = (clickedAnnotation.Author == AuthorType.Inspector && ActiveRole == AuthorType.Verifier) ||
                                          (clickedAnnotation.Author == AuthorType.Verifier && ActiveRole == AuthorType.Inspector);

                    if (isNestablePair)
                    {
                        _currentMode = InteractionMode.Drawing;
                        _interactionStartPoint = new SKPoint((float)clickedAnnotation.CenterX, (float)clickedAnnotation.CenterY);
                        _previewAnnotation = new AnnotationModel { Author = ActiveRole, CenterX = clickedAnnotation.CenterX, CenterY = clickedAnnotation.CenterY, Radius = 0 };
                    }
                    else if (IsAnnotationEditable(clickedAnnotation))
                    {
                        // בחירת עיגול קיים; גרירה מזיזה אותו, גרירה מהשפה משנה את גודלו
                        // select an existing circle; dragging it moves it, dragging its rim resizes it
                        SelectedAnnotation = clickedAnnotation;
                        BeginEdit(clickedAnnotation, imagePoint.Value, new SKPoint(x, y));
                    }
                }
                else
                {
                    // ציור עיגול חדש לגמרי
                    SelectedAnnotation = null;
                    _currentMode = InteractionMode.Drawing;
                    _interactionStartPoint = imagePoint.Value; // כאן משתמשים בנקודת התמונה
                    _previewAnnotation = new AnnotationModel { Author = ActiveRole, CenterX = imagePoint.Value.X, CenterY = imagePoint.Value.Y, Radius = 0 };
                    CurrentCanvasCursor = _drawCursor;
                }
            }

            InvalidateCanvas();
        }

        /// <summary>
        /// Updates the view based on mouse movement during panning or drawing.
        /// </summary>
        public void UpdateInteraction(float x, float y)
        {
            switch (_currentMode)
            {
                case InteractionMode.Panning:
                    _panOffset = new SKPoint(_panStartOffset.X + (x - _interactionStartPoint.X), _panStartOffset.Y + (y - _interactionStartPoint.Y));
                    InvalidateCanvas();
                    break;
                case InteractionMode.Moving:
                case InteractionMode.Resizing:
                    UpdateEdit(x, y);
                    break;
                case InteractionMode.Drawing:
                    SKPoint? currentImagePoint = ScreenToImageCoordinates(new SKPoint(x, y));
                    if (currentImagePoint == null || _previewAnnotation == null) return;

                    float clampedX = Math.Max(0f, Math.Min(1f, currentImagePoint.Value.X));
                    float clampedY = Math.Max(0f, Math.Min(1f, currentImagePoint.Value.Y));

                    // M1: the circle passes through the pointer in every direction (pixels; Radius is a fraction of the width)
                    _previewAnnotation.Radius = PixelDistance(new SKPoint(clampedX, clampedY), _interactionStartPoint.X, _interactionStartPoint.Y)
                                                / _currentBitmap.Width;
                    InvalidateCanvas();
                    break;
            }
        }

        /// <summary>
        /// Finalizes an interaction, creating an annotation if one was being drawn.
        /// </summary>
        public void EndInteraction(float x, float y)
        {
            // MODIFIED: Reset the cursor to the default arrow.
            CurrentCanvasCursor = _defaultCursor;

            if (_editTarget != null)       // a move or resize ends (also if a right press turned the drag into panning)
            {
                var a = _editTarget;
                var after = (a.CenterX, a.CenterY, a.Radius);
                if (after != _editBefore)
                    ExecuteCommand(new ChangeAnnotationGeometryCommand(a, _editBefore, after, _userName));   // undoable
                _editTarget = null;
            }
            if (_currentMode == InteractionMode.Drawing && _previewAnnotation != null)
            {
                if (_currentBitmap != null && _previewAnnotation.Radius * _currentBitmap.Width > EditorInteraction.MinDrawnRadiusPx)
                {
                    ExecuteCommand(new AddAnnotationCommand(CurrentAnnotations, _previewAnnotation));
                    SelectedAnnotation = _previewAnnotation;
                }
            }
            _currentMode = InteractionMode.None;
            _previewAnnotation = null;
            InvalidateCanvas();
        }

        /// <summary>
        /// Zooms the canvas view in or out, centered on the mouse cursor position.
        /// </summary>
        public void Zoom(float factor, float anchorX, float anchorY)
        {
            if (_lastCanvasInfo.Width == 0) return;

            float oldScale = _zoomScale;
            // M11: the lower limit follows the picture (a large DICOM fits below 0.1), and zooming out never enlarges
            float min = Math.Min(0.1f, _fitScale * 0.5f);
            _zoomScale = Math.Clamp(_zoomScale * factor, min, 10.0f);
            if (factor < 1f) _zoomScale = Math.Min(_zoomScale, oldScale);
            if (factor > 1f) _zoomScale = Math.Max(_zoomScale, oldScale);
            float scaleRatio = _zoomScale / oldScale;

            float canvasCenterX = _lastCanvasInfo.Width / 2f;
            float canvasCenterY = _lastCanvasInfo.Height / 2f;
            _panOffset = new SKPoint(
                (anchorX - canvasCenterX) - scaleRatio * (anchorX - canvasCenterX - _panOffset.X),
                (anchorY - canvasCenterY) - scaleRatio * (anchorY - canvasCenterY - _panOffset.Y)
            );
            InvalidateCanvas();
        }

        /// <summary>
        /// Initiates a pan operation.
        /// </summary>
        public void StartPan(float x, float y)
        {
            // MODIFIED: Set the cursor to the panning cursor.
            CurrentCanvasCursor = _panCursor;

            _currentMode = InteractionMode.Panning;
            _interactionStartPoint = new SKPoint(x, y);
            _panStartOffset = _panOffset;
        }

        /// <summary>
        /// Resets the view to fit the image within the canvas.
        /// </summary>
        private void FitImageToView()
        {
            if (_currentBitmap == null || _lastCanvasInfo.Width == 0) return;
            var widthScale = (float)_lastCanvasInfo.Width / _currentBitmap.Width;
            var heightScale = (float)_lastCanvasInfo.Height / _currentBitmap.Height;
            _zoomScale = Math.Min(widthScale, heightScale);
            _fitScale = _zoomScale;
            _panOffset = SKPoint.Empty;
            _rotationDegrees = 0f;
            InvalidateCanvas();
        }

        private void ResetView(object? _ = null)
        {
            FitImageToView();
        }

        /// <summary>
        /// Rotates the image by a specified angle.
        /// </summary>
        private void Rotate(float angle)
        {
            _rotationDegrees = (_rotationDegrees + angle) % 360;   // a view setting, not saved (L3): not an unsaved change
            InvalidateCanvas();
        }

        private bool ShouldShowAnnotation(AnnotationModel annotation)
        {
            return annotation.Author switch
            {
                AuthorType.Inspector => ShowInspectorAnnotations,
                AuthorType.Verifier => ShowVerifierAnnotations,
                AuthorType.AI => ShowAiAnnotations,
                _ => true
            };
        }

        private SKColor GetAnnotationSKColor(AnnotationModel annotation)
        {
            if (annotation.IsSelected) return SKColors.LimeGreen;     // on screen only; exports use the author colour (M3)
            return PictureRenderer.ColorOf(annotation.Author);
        }

        /// <summary>
        /// Converts screen coordinates (from the UI) to relative image coordinates (0-1).
        /// </summary>
        private SKPoint? ScreenToImageCoordinates(SKPoint screenPoint)
        {
            if (_currentBitmap == null || _lastCanvasInfo.Width == 0) return null;

            var matrix = SKMatrix.CreateIdentity();
            matrix = matrix.PostConcat(SKMatrix.CreateTranslation(-_currentBitmap.Width / 2f, -_currentBitmap.Height / 2f));
            matrix = matrix.PostConcat(SKMatrix.CreateScale(_zoomScale, _zoomScale));
            matrix = matrix.PostConcat(SKMatrix.CreateRotationDegrees(_rotationDegrees));
            matrix = matrix.PostConcat(SKMatrix.CreateTranslation(_panOffset.X, _panOffset.Y));
            matrix = matrix.PostConcat(SKMatrix.CreateTranslation(_lastCanvasInfo.Width / 2f, _lastCanvasInfo.Height / 2f));

            if (!matrix.TryInvert(out var invertedMatrix)) return null;

            SKPoint imagePixelPoint = invertedMatrix.MapPoint(screenPoint);
            return new SKPoint(imagePixelPoint.X / _currentBitmap.Width, imagePixelPoint.Y / _currentBitmap.Height);
        }

        /// <summary>
        /// Checks if a click at a given point hits any existing annotation.
        /// </summary>
        private AnnotationModel CheckForAnnotationHit(SKPoint relativePoint)
        {
            if (_currentBitmap == null || CurrentAnnotations == null) return null;
            for (int i = CurrentAnnotations.Count - 1; i >= 0; i--)
            {
                var annotation = CurrentAnnotations[i];
                // R4-M3 / M2: measured in image pixels, so the grab band is the same all round (it was 23 % wider above
                // and below on a 3520 x 4318 picture); 5 screen pixels outside the line still grab it
                double rPx = annotation.Radius * _currentBitmap.Width;
                if (PixelDistance(relativePoint, annotation.CenterX, annotation.CenterY) <= rPx + EditorInteraction.GrabBandScreenPx / _zoomScale) return annotation;
            }
            return null;
        }

        /// <summary>
        /// Starts moving or resizing a circle the user may edit: a press near its rim resizes, elsewhere inside moves.
        /// Nothing changes until the pointer has moved a few pixels, so a click only selects.
        /// </summary>
        private void BeginEdit(AnnotationModel annotation, SKPoint imagePoint, SKPoint screenPoint)
        {
            if (_currentBitmap == null) { _currentMode = InteractionMode.None; return; }
            _editTarget = annotation;
            _editBefore = (annotation.CenterX, annotation.CenterY, annotation.Radius);
            _editGrab = imagePoint;
            _editGrabScreen = screenPoint;
            _editDragging = false;
            double rPx = annotation.Radius * _currentBitmap.Width;
            double rim = Math.Min(EditorInteraction.RimBandScreenPx / _zoomScale, EditorInteraction.RimMaxFraction * rPx);      // rim band, image pixels
            // R4-M3: the resize band is centred on the visible line (inside and just outside it)
            bool onRim = Math.Abs(PixelDistance(imagePoint, annotation.CenterX, annotation.CenterY) - rPx) <= rim;
            _currentMode = onRim ? InteractionMode.Resizing : InteractionMode.Moving;
            CurrentCanvasCursor = onRim ? Cursors.SizeNWSE : Cursors.SizeAll;
        }

        private void UpdateEdit(float x, float y)
        {
            if (_editTarget == null || _currentBitmap == null) return;
            if (!_editDragging)
            {
                float dxs = x - _editGrabScreen.X, dys = y - _editGrabScreen.Y;
                if (dxs * dxs + dys * dys < EditorInteraction.ClickScreenPx * EditorInteraction.ClickScreenPx) return;   // still a click
                _editDragging = true;
            }
            SKPoint? p = ScreenToImageCoordinates(new SKPoint(x, y));
            if (p == null) return;
            if (_currentMode == InteractionMode.Moving)
            {
                _editTarget.CenterX = Math.Clamp(_editBefore.X + (p.Value.X - _editGrab.X), 0.0, 1.0);
                _editTarget.CenterY = Math.Clamp(_editBefore.Y + (p.Value.Y - _editGrab.Y), 0.0, 1.0);
            }
            else
            {
                // radius = distance from the centre to the pointer (at least 6 px, as small as a drawn circle may be)
                double rPx = PixelDistance(p.Value, _editTarget.CenterX, _editTarget.CenterY);
                _editTarget.Radius = Math.Max(rPx, EditorInteraction.MinResizedRadiusPx) / _currentBitmap.Width;
            }
            InvalidateCanvas();
        }

        /// <summary>Distance in image pixels between a relative point and a relative centre.</summary>
        private double PixelDistance(SKPoint p, double centerX, double centerY)
        {
            double dx = (p.X - centerX) * _currentBitmap.Width, dy = (p.Y - centerY) * _currentBitmap.Height;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>
        /// Determines if the current user is allowed to edit a given annotation.
        /// </summary>
        private bool IsAnnotationEditable(AnnotationModel annotation)
        {
            if (annotation == null) return false;

            // *** השינוי החדש: אם העיגול נוצר על ידי ה-AI, הוא תמיד ניתן לבחירה ומחיקה ***
            if (annotation.Author == AuthorType.AI) return true;

            if (IsDualRoleUser)
            {
                return annotation.Author == AuthorType.Inspector || annotation.Author == AuthorType.Verifier;
            }
            return annotation.Author == _currentUserRole;
        }
    }
}
