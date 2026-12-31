using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;
using SkiaSharp;
using SkiaMaps.Maps;

namespace SkiaMaps.ViewModels
{
    internal static class ColorBrushes
    {
        public static IBrush FromHex(string hex, string fallbackHex)
        {
            SKColor color = MapColors.TryParse(hex, out var parsed)
                ? parsed
                : MapColors.ParseOr(fallbackHex, new SKColor(0x80, 0x80, 0x80));
            return new SolidColorBrush(Color.FromArgb(color.Alpha, color.Red, color.Green, color.Blue));
        }
    }

    /// <summary>Editable view-model wrapper around one <see cref="LayerSettings"/> model.</summary>
    public sealed class LayerSettingsViewModel : ObservableObject
    {
        private const string NoLabelText = "(none)";

        private readonly LayerSettings _model;
        private readonly Action _onChanged;

        private string _fillColorText;
        private string _borderColorText;
        private string _selectedLabelField;
        private IBrush _fillBrush;
        private IBrush _borderBrush;

        public LayerSettingsViewModel(LayerSettings model, IEnumerable<string> labelColumns, Action onChanged)
        {
            _model = model ?? throw new ArgumentNullException(nameof(model));
            _onChanged = onChanged;

            var fields = new List<string> { NoLabelText };
            if (labelColumns != null)
            {
                foreach (var column in labelColumns)
                {
                    if (string.IsNullOrWhiteSpace(column)) continue;
                    if (!fields.Any(f => string.Equals(f, column, StringComparison.OrdinalIgnoreCase)))
                        fields.Add(column);
                }
            }

            if (!string.IsNullOrWhiteSpace(model.LabelField) &&
                !fields.Any(f => string.Equals(f, model.LabelField, StringComparison.OrdinalIgnoreCase)))
            {
                fields.Add(model.LabelField);
            }

            AvailableLabelFields = fields;
            _selectedLabelField = ResolveLabelField(model.LabelField);
            _fillColorText = model.FillColor ?? string.Empty;
            _borderColorText = model.BorderColor ?? string.Empty;
            _fillBrush = ColorBrushes.FromHex(model.FillColor, "#FFFFFF");
            _borderBrush = ColorBrushes.FromHex(model.BorderColor, "#000000");
        }

        public string LayerName => string.IsNullOrWhiteSpace(_model.LayerName)
            ? (string.IsNullOrWhiteSpace(_model.FolderName) ? "Layer" : _model.FolderName)
            : _model.LayerName;

        public bool IsDynamic => _model.Kind == LayerKind.AirTargets;

        public string Summary => _model.Kind == LayerKind.AirTargets
            ? "Dynamic · simulated · 1 s tick"
            : "Static shapefile · cached bitmap";

        public List<string> AvailableLabelFields { get; }

        public bool ShowLayer
        {
            get => _model.ShowLayer;
            set
            {
                if (_model.ShowLayer == value) return;
                _model.ShowLayer = value;
                OnPropertyChanged();
                _onChanged?.Invoke();
            }
        }

        public bool ShowLabel
        {
            get => _model.ShowLabel;
            set
            {
                if (_model.ShowLabel == value) return;
                _model.ShowLabel = value;
                OnPropertyChanged();
                _onChanged?.Invoke();
            }
        }

        public decimal? LayerIndex
        {
            get => _model.LayerIndex;
            set
            {
                if (!value.HasValue) return;
                int index = (int)Math.Round(value.Value);
                if (index < 0) index = 0;
                if (_model.LayerIndex == index) return;
                _model.LayerIndex = index;
                OnPropertyChanged();
                _onChanged?.Invoke();
            }
        }

        public decimal? Thickness
        {
            get => (decimal)_model.Thickness;
            set
            {
                if (!value.HasValue) return;
                double thickness = Math.Round((double)value.Value, 2);
                if (thickness < 0) thickness = 0;
                if (thickness > 20) thickness = 20;
                if (Math.Abs(_model.Thickness - thickness) < 1e-9) return;
                _model.Thickness = thickness;
                OnPropertyChanged();
                _onChanged?.Invoke();
            }
        }

        public string SelectedLabelField
        {
            get => _selectedLabelField;
            set
            {
                string resolved = ResolveLabelField(value);
                if (string.Equals(_selectedLabelField, resolved, StringComparison.Ordinal)) return;

                _selectedLabelField = resolved;
                string modelValue = resolved == NoLabelText ? string.Empty : resolved;
                if (!string.Equals(_model.LabelField, modelValue, StringComparison.Ordinal))
                    _model.LabelField = modelValue;

                OnPropertyChanged();
                _onChanged?.Invoke();
            }
        }

        public string FillColorText
        {
            get => _fillColorText;
            set
            {
                value ??= string.Empty;
                if (_fillColorText == value) return;
                _fillColorText = value;
                OnPropertyChanged();

                if (MapColors.TryNormalize(value, out string normalized) &&
                    !string.Equals(_model.FillColor, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    _model.FillColor = normalized;
                    _fillBrush = ColorBrushes.FromHex(normalized, "#FFFFFF");
                    OnPropertyChanged(nameof(FillBrush));
                    _onChanged?.Invoke();
                }
            }
        }

        public string BorderColorText
        {
            get => _borderColorText;
            set
            {
                value ??= string.Empty;
                if (_borderColorText == value) return;
                _borderColorText = value;
                OnPropertyChanged();

                if (MapColors.TryNormalize(value, out string normalized) &&
                    !string.Equals(_model.BorderColor, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    _model.BorderColor = normalized;
                    _borderBrush = ColorBrushes.FromHex(normalized, "#000000");
                    OnPropertyChanged(nameof(BorderBrush));
                    _onChanged?.Invoke();
                }
            }
        }

        public IBrush FillBrush => _fillBrush;
        public IBrush BorderBrush => _borderBrush;

        private string ResolveLabelField(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || string.Equals(value, NoLabelText, StringComparison.Ordinal))
                return NoLabelText;

            foreach (var field in AvailableLabelFields)
            {
                if (string.Equals(field, value, StringComparison.OrdinalIgnoreCase))
                    return field;
            }
            return NoLabelText;
        }
    }
}
