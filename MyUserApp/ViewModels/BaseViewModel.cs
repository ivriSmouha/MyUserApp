using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace MyUserApp.ViewModels
{
    /// <summary>
    /// A base class for all ViewModels in the application.
    /// It implements the INotifyPropertyChanged interface to allow two-way data binding
    /// between the ViewModel and the View.
    /// </summary>
    public abstract class BaseViewModel : INotifyPropertyChanged
    {
        /// <summary>
        /// Event that is raised when a property value changes.
        /// The View listens to this event to know when to update its display.
        /// </summary>
        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>
        /// Raises the PropertyChanged event to notify the UI of a property update.
        /// </summary>
        /// <param name="propertyName">The name of the property that changed.
        /// This is automatically filled by the compiler thanks to the [CallerMemberName] attribute.</param>
        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        /// <summary>
        /// D6: the usual setter body: stores the value and raises PropertyChanged when it changed. Returns true when it did,
        /// so a setter can do its extra work (mark unsaved, redraw) only then.
        /// </summary>
        protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (System.Collections.Generic.EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        /// <summary>For copies made with MemberwiseClone: the copy must not notify the original's listeners.</summary>
        protected void ClearPropertyChangedHandlers() => PropertyChanged = null;
    }  
}