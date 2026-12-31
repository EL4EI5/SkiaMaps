using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;
using SkiaMaps.Maps;

namespace SkiaMaps.ViewModels
{
    /// <summary>Editable view-model wrapper around the global <see cref="MapSettings"/>.</summary>
    public sealed class MapSettingsViewModel : ObservableObject
    {
        private readonly MapSettings _model;
        private readonly Action _onChanged;

        private string _fontFamily;
        private string _textColorText;
        private string _backgroundColorText;
        private IBrush _textBrush;
        private IBrush _backgroundBrush;

        public MapSettingsViewModel(MapSettings model, Action onChanged)
        {
            _model = model ?? throw new ArgumentNullException(nameof(model));
            _onChanged = onChanged;

            FontFamilies = new List<string>
            {
                "Segoe UI", "Arial", "Tahoma", "Verdana", "Calibri", "Consolas", "Georgia", "Times New Roman", "Inter"
            };

            string family = string.IsNullOrWhiteSpace(model.FontFamily) ? "Segoe UI" : model.FontFamily.Trim();
            var match = FontFamilies.FirstOrDefault(f => string.Equals(f, family, StringComparison.OrdinalIgnoreCase));
            if (match == null)
            {
                FontFamilies.Insert(0, family);
                match = family;
            }
            _fontFamily = match;

            _textColorText = model.TextColor ?? string.Empty;
            _backgroundColorText = model.BackgroundColor ?? string.Empty;
            _textBrush = ColorBrushes.FromHex(model.TextColor, "#1F2937");
            _backgroundBrush = ColorBrushes.FromHex(model.BackgroundColor, "#B1D9FF");
        }

        public List<string> FontFamilies { get; }

        public string FontFamily
        {
            get => _fontFamily;
            set
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                var match = FontFamilies.FirstOrDefault(f => string.Equals(f, value.Trim(), StringComparison.OrdinalIgnoreCase));
                string resolved = match ?? value.Trim();
                if (string.Equals(_fontFamily, resolved, StringComparison.Ordinal)) return;

                _fontFamily = resolved;
                _model.FontFamily = resolved;
                OnPropertyChanged();
                _onChanged?.Invoke();
            }
        }

        public decimal? FontSize
        {
            get => (decimal)_model.FontSize;
            set
            {
                if (!value.HasValue) return;
                double size = Math.Clamp(Math.Round((double)value.Value, 1), 6.0, 64.0);
                if (Math.Abs(_model.FontSize - size) < 1e-9) return;
                _model.FontSize = size;
                OnPropertyChanged();
                OnPropertyChanged(nameof(FontSizeText));
                _onChanged?.Invoke();
            }
        }

        public string FontSizeText => $"{_model.FontSize:0.#} px";

        public double Brightness
        {
            get => _model.Brightness;
            set
            {
                double v = Math.Clamp(Math.Round(value, 3), -1.0, 1.0);
                if (Math.Abs(_model.Brightness - v) < 1e-9) return;
                _model.Brightness = v;
                OnPropertyChanged();
                OnPropertyChanged(nameof(BrightnessText));
                _onChanged?.Invoke();
            }
        }

        public string BrightnessText => _model.Brightness.ToString("+0.00;-0.00;0.00");

        public double Contrast
        {
            get => _model.Contrast;
            set
            {
                double v = Math.Clamp(Math.Round(value, 3), 0.0, 2.0);
                if (Math.Abs(_model.Contrast - v) < 1e-9) return;
                _model.Contrast = v;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ContrastText));
                _onChanged?.Invoke();
            }
        }

        public string ContrastText => _model.Contrast.ToString("0.00");

        public string TextColorText
        {
            get => _textColorText;
            set
            {
                value ??= string.Empty;
                if (_textColorText == value) return;
                _textColorText = value;
                OnPropertyChanged();

                if (MapColors.TryNormalize(value, out string normalized) &&
                    !string.Equals(_model.TextColor, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    _model.TextColor = normalized;
                    _textBrush = ColorBrushes.FromHex(normalized, "#1F2937");
                    OnPropertyChanged(nameof(TextBrush));
                    _onChanged?.Invoke();
                }
            }
        }

        public string BackgroundColorText
        {
            get => _backgroundColorText;
            set
            {
                value ??= string.Empty;
                if (_backgroundColorText == value) return;
                _backgroundColorText = value;
                OnPropertyChanged();

                if (MapColors.TryNormalize(value, out string normalized) &&
                    !string.Equals(_model.BackgroundColor, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    _model.BackgroundColor = normalized;
                    _backgroundBrush = ColorBrushes.FromHex(normalized, "#B1D9FF");
                    OnPropertyChanged(nameof(BackgroundBrush));
                    _onChanged?.Invoke();
                }
            }
        }

        public IBrush TextBrush => _textBrush;
        public IBrush BackgroundBrush => _backgroundBrush;
    }
}
