using CommunityToolkit.Maui.Views;

namespace Pontuei.App.Controls;

/// <summary>
/// Popup de seleção de data com grade de calendário mensal.
/// Uso:
///   var popup = new CalendarPopup(currentDate);
///   var result = await this.ShowPopupAsync(popup);
///   if (result is DateOnly picked) { /* usa picked */ }
/// </summary>
public partial class CalendarPopup : Popup<object>
{
    // ── Estado ────────────────────────────────────────────────────────────
    private DateOnly _displayMonth;   // mês/ano exibido atualmente
    private DateOnly _selected;       // dia selecionado (pode mudar ao navegar)
    private Border? _selectedBorder;  // referência ao botão atualmente marcado

    // Nomes de meses em pt-BR sem depender de Culture do device
    private static readonly string[] _monthNames =
    [
        "Janeiro", "Fevereiro", "Março", "Abril", "Maio", "Junho",
        "Julho", "Agosto", "Setembro", "Outubro", "Novembro", "Dezembro"
    ];

    // ── Construtor ────────────────────────────────────────────────────────

    public CalendarPopup(DateOnly initialDate)
    {
        InitializeComponent();
        _selected = initialDate;
        _displayMonth = new DateOnly(initialDate.Year, initialDate.Month, 1);
        RenderCalendar();
    }

    // ── Navegação de mês ──────────────────────────────────────────────────

    private void OnPrevMonthTapped(object sender, TappedEventArgs e)
    {
        _displayMonth = _displayMonth.AddMonths(-1);
        RenderCalendar();
    }

    private void OnNextMonthTapped(object sender, TappedEventArgs e)
    {
        _displayMonth = _displayMonth.AddMonths(1);
        RenderCalendar();
    }

    // ── Renderiza a grade de dias ──────────────────────────────────────────

    private void RenderCalendar()
    {
        MonthYearLabel.Text = $"{_monthNames[_displayMonth.Month - 1]} {_displayMonth.Year}";

        DaysGrid.Children.Clear();
        _selectedBorder = null;

        var today = DateOnly.FromDateTime(DateTime.Today);
        var firstDay = new DateOnly(_displayMonth.Year, _displayMonth.Month, 1);
        int daysInMonth = DateTime.DaysInMonth(_displayMonth.Year, _displayMonth.Month);

        // DayOfWeek: Sunday=0 … Saturday=6  (compatível com a grade D,S,T,Q,Q,S,S)
        int startCol = (int)firstDay.DayOfWeek;

        int row = 0;
        int col = startCol;

        for (int day = 1; day <= daysInMonth; day++)
        {
            var date = new DateOnly(_displayMonth.Year, _displayMonth.Month, day);
            bool isSelected = date == _selected;
            bool isToday = date == today;

            // Célula do dia
            var label = new Label
            {
                Text = day.ToString(),
                FontFamily = isSelected ? "PoppinsBold" : "PoppinsRegular",
                FontSize = 13,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
                TextColor = isSelected ? Colors.White
                           : isToday ? Color.FromArgb("#3A6B4A")
                           : Color.FromArgb("#E5E5EA"),
                InputTransparent = true
            };

            var cell = new Border
            {
                WidthRequest = 36,
                HeightRequest = 36,
                StrokeThickness = isToday && !isSelected ? 1.5 : 0,
                Stroke = isToday && !isSelected
                    ? new SolidColorBrush(Color.FromArgb("#3A6B4A"))
                    : new SolidColorBrush(Colors.Transparent),
                BackgroundColor = isSelected ? Color.FromArgb("#3A6B4A") : Colors.Transparent,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
                Content = label
            };
            cell.StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 };

            // Captura do dia para o lambda (evita closure sobre variável de loop)
            var capturedDate = date;
            var capturedCell = cell;
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) => OnDayTapped(capturedDate, capturedCell);
            cell.GestureRecognizers.Add(tap);

            if (isSelected) _selectedBorder = cell;

            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, col);
            DaysGrid.Children.Add(cell);

            col++;
            if (col > 6) { col = 0; row++; }
        }
    }

    // ── Seleção de dia ────────────────────────────────────────────────────

    private void OnDayTapped(DateOnly date, Border cell)
    {
        // Desmarca o anterior
        if (_selectedBorder != null)
        {
            _selectedBorder.BackgroundColor = Colors.Transparent;
            _selectedBorder.StrokeThickness = 0;
            if (_selectedBorder.Content is Label prevLabel)
            {
                var prevDate = _selected; // data anteriormente selecionada
                bool wasToday = prevDate == DateOnly.FromDateTime(DateTime.Today);
                prevLabel.TextColor = wasToday ? Color.FromArgb("#3A6B4A") : Color.FromArgb("#E5E5EA");
                prevLabel.FontFamily = "PoppinsRegular";
                if (wasToday)
                {
                    _selectedBorder.StrokeThickness = 1.5;
                    _selectedBorder.Stroke = new SolidColorBrush(Color.FromArgb("#3A6B4A"));
                }
            }
        }

        // Marca o novo
        _selected = date;
        _selectedBorder = cell;
        cell.BackgroundColor = Color.FromArgb("#3A6B4A");
        cell.StrokeThickness = 0;
        if (cell.Content is Label lbl)
        {
            lbl.TextColor = Colors.White;
            lbl.FontFamily = "PoppinsBold";
        }
    }

    // ── Botões Cancelar / Confirmar ───────────────────────────────────────

    private void OnCancelTapped(object sender, TappedEventArgs e)
        => CloseAsync();   // fecha sem resultado → chamador ignora

    private void OnConfirmTapped(object sender, TappedEventArgs e)
        => CloseAsync(_selected);   // retorna DateOnly selecionado
}
