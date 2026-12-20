using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;

namespace ServiceDeskWpf;

internal record Ticket(int Id, string Item, string Owner, DateTime Due, string Status);

internal record ReadResult(List<Ticket> Tickets, List<string> Warnings);

internal static class TestData
{
    public static List<Ticket> Create(DateTime today) =>
    [
        new Ticket(101, "Заказ А", "Бариста А", today.AddDays(-2), "Открыта"),
      new Ticket(102, "Заказ Б", "Бариста Б", today.AddDays(-1), "Завершена")
    ];

    public static int CountOverdue(IEnumerable<Ticket> tickets, DateTime today) =>
        tickets.Count(t => t.Status != "Завершена" && t.Due.Date < today.Date);
}

internal static class CsvStore
{
    private const string Header = "Id;Item;Owner;Due;Status";

    public static ReadResult Read(string path)
    {
        var tickets = new List<Ticket>();
        var warnings = new List<string>();
        var lines = File.ReadAllLines(path, Encoding.UTF8);
        if (lines.Length == 0 || lines[0].TrimStart('\uFEFF') != Header)
            throw new InvalidDataException($"Ожидается заголовок {Header}");
        for (int index = 1; index < lines.Length; index++)
        {
            if (string.IsNullOrWhiteSpace(lines[index])) continue;
            var cells = lines[index].Split(';');
            string? reason = null;
            if (cells.Length != 5) reason = "ожидается пять полей";
            else if (!int.TryParse(cells[0], out _)) reason = "неверный Id";
            else if (string.IsNullOrWhiteSpace(cells[1]) ||
                     string.IsNullOrWhiteSpace(cells[2])) reason = "пустое обязательное поле";
            else if (!DateTime.TryParseExact(cells[3], "dd.MM.yyyy",
                     CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) reason = "неверная дата";
            else if (cells[4] != "Открыта" && cells[4] != "Завершена") reason = "неверный статус";
            if (reason != null) { warnings.Add($"Строка {index + 1}: {reason}"); continue; }
            tickets.Add(new Ticket(int.Parse(cells[0], CultureInfo.InvariantCulture), cells[1], cells[2],
                DateTime.ParseExact(cells[3], "dd.MM.yyyy", CultureInfo.InvariantCulture), cells[4]));
        }
        return new ReadResult(tickets, warnings);
    }

    public static void Write(string path, IEnumerable<Ticket> tickets)
    {
        var lines = new List<string> { Header };
        foreach (var t in tickets)
        {
            if (new[] { t.Item, t.Owner, t.Status }.Any(value => value.Contains(';') || value.Contains('\n') || value.Contains('\r')))
                throw new InvalidDataException("В поле нельзя использовать разделитель или перевод строки");
            lines.Add($"{t.Id};{t.Item};{t.Owner};{t.Due.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)};{t.Status}");
        }
        File.WriteAllLines(path, lines, Encoding.UTF8);
    }

    public static int CountOverdue(IEnumerable<Ticket> tickets, DateTime today) =>
        tickets.Count(t => t.Status != "Завершена" && t.Due.Date < today.Date);
}

// Optional extension: adapt the order, then reuse the accepted strict reader.
internal static class HeaderExchange
{
    private static readonly string[] Columns = ["Id", "Item", "Owner", "Due", "Status"];

    public static ReadResult Read(string path)
    {
        var lines = File.ReadAllLines(path, Encoding.UTF8);
        if (lines.Length == 0) throw new InvalidDataException("Отсутствует заголовок CSV");
        var header = lines[0].TrimStart('\uFEFF').Split(';');
        if (header.Length != Columns.Length ||
            header.Distinct(StringComparer.Ordinal).Count() != Columns.Length ||
            Columns.Any(name => !header.Contains(name, StringComparer.Ordinal)))
            throw new InvalidDataException("Заголовок должен содержать Id, Item, Owner, Due, Status по одному разу");
        var order = Columns.Select(name => Array.IndexOf(header, name)).ToArray();
        var normalized = new List<string> { string.Join(';', Columns) };
        foreach (var line in lines.Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line)) { normalized.Add(line); continue; }
            var cells = line.Split(';');
            // Preserve malformed rows and physical line numbers for the existing validator.
            normalized.Add(cells.Length == Columns.Length ? string.Join(';', order.Select(i => cells[i])) : line);
        }
        var temp = Path.GetTempFileName();
        try { File.WriteAllLines(temp, normalized, Encoding.UTF8); return CsvStore.Read(temp); }
        finally { File.Delete(temp); }
    }
}

internal static class OperatorView
{
    public static List<Ticket> Select(IEnumerable<Ticket> rows, DateTime today) =>
        rows.Where(t => t.Status == "Открыта" && t.Due.Date < today.Date)
            .OrderBy(t => t.Due).ThenBy(t => t.Id).ToList();
}

public partial class MainWindow : Window
{
    private List<Ticket> tickets = new();
    private DateTime CheckDate => ControlDate.SelectedDate!.Value.Date;

    public MainWindow(string? csvPath = null, DateTime? checkDate = null)
    {
        InitializeComponent();
        ControlDate.SelectedDate = checkDate ?? new DateTime(2026, 10, 1);
        if (csvPath != null) Loaded += (_, _) => LoadCsv(csvPath);
    }

    private void ControlDate_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (ControlDate.SelectedDate is null)
            ControlDate.SelectedDate = new DateTime(2026, 10, 1);
    }

    private void LoadTestData_Click(object sender, RoutedEventArgs e) => LoadTestData();

    private void LoadTestData()
    {
        tickets = TestData.Create(CheckDate);
        TicketsGrid.ItemsSource = tickets.ToList();
        StatusText.Text = $"Тестовых записей: {tickets.Count}";
    }

    private void OpenCsv_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Выбор CSV",
            Filter = "CSV-файлы (*.csv)|*.csv"
        };
        if (dlg.ShowDialog() == true) LoadCsv(dlg.FileName);
    }

    private void LoadCsv(string path)
    {
        try
        {
            var result = FlexibleHeader.IsChecked == true
                ? HeaderExchange.Read(path)
                : CsvStore.Read(path);
            tickets = result.Tickets;
            TicketsGrid.ItemsSource = tickets.ToList();
            StatusText.Text = $"Загружено: {tickets.Count}; пропущено: {result.Warnings.Count}";
            if (result.Warnings.Count > 0)
                MessageBox.Show(string.Join(Environment.NewLine, result.Warnings), "Предупреждения импорта");
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Ошибка импорта"); }
    }

    private void SaveCsv_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Экспорт CSV",
            Filter = "CSV-файлы (*.csv)|*.csv",
            FileName = "export.csv"
        };
        if (dlg.ShowDialog() == true)
        {
            try
            {
                CsvStore.Write(dlg.FileName, tickets);
                StatusText.Text = $"Экспортировано: {tickets.Count}";
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Ошибка экспорта"); }
        }
    }

    private void CountOverdue_Click(object sender, RoutedEventArgs e) =>
        StatusText.Text = $"Просрочено: {CsvStore.CountOverdue(tickets, CheckDate)}";

    private void SelectForOperator_Click(object sender, RoutedEventArgs e)
    {
        var selected = OperatorView.Select(tickets, CheckDate);
        TicketsGrid.ItemsSource = selected;
        StatusText.Text = $"Для оператора: {selected.Count}; всего: {tickets.Count}";
    }

    private void ShowAll_Click(object sender, RoutedEventArgs e)
    {
        TicketsGrid.ItemsSource = tickets.ToList();
        StatusText.Text = $"Все записи: {tickets.Count}";
    }
}