# WPF color picker

Copy ColorPicker.xaml, ColorPicker.xaml.cs and HsvColor.cs into another WPF project and update the namespace / x:Class together. No packages, application resource keys, theme services, persistence, or dialog dependencies are required. The control inherits text styling from its host.

Bind SelectedColor (System.Windows.Media.Color) two-way. PreviousColor is the restore swatch. Supply RecentColors as an IEnumerable<Color> (use ObservableCollection<Color> for live updates). IsHexValid is a read-only dependency property that a host can bind to its accept button. The host owns commit/cancel, persistence, and adding accepted colors to history. No color is committed to history by the control itself.

Hex accepts #RRGGBB and #AARRGGBB. HSV uses hue 0?360 degrees, saturation/value 0?1; RGB and opacity use 0?255. Drag in the rectangle or use arrow keys (Shift for larger steps); the hue bar and channel sliders also support keyboard input. Hue is retained for achromatic colors. The theme dialog is an example host and keeps up to 20 accepted recent colors during the application session.

Channel text boxes commit on Enter or focus loss; whole numbers are clamped to 0?255 and invalid text restores the last value. Press and hold anywhere on the hue bar to immediately move the selection and continue dragging.
