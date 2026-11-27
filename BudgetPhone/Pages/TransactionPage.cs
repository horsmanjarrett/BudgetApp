using BudgetPhone.Services;

namespace BudgetPhone.Pages;

/// <summary>One transaction: change its category, and attach receipt photos or files (they're saved on the PC).</summary>
public class TransactionPage(ApiClient api) : BudgetPage(api, "Transaction"), IQueryAttributable
{
    TxDto? _tx;
    List<CategoryDto> _cats = [];

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("tx", out var t)) _tx = (TxDto)t;
    }

    protected override async Task<IEnumerable<View>> BuildAsync()
    {
        if (_tx is not { } t) return [];
        _cats = await Api.GetAsync<List<CategoryDto>>("api/categories");
        var receipts = await Api.GetAsync<List<ReceiptDto>>($"api/transactions/{t.Id}/receipts");

        var details = Ui.Card(
            Ui.Title(t.Merchant.Length > 0 ? t.Merchant : t.Description),
            new Label { Text = Fmt.Money(t.Amount), FontSize = 26, FontAttributes = FontAttributes.Bold, TextColor = Fmt.AmountColor(t.Amount) },
            Ui.Caption(t.Description),
            Ui.Row("Date", Fmt.Date(t.Date, "dddd MMM d, yyyy")),
            Ui.Row("Account", t.Account));

        View category;
        if (t.IsSplit)
            category = Ui.Card(Ui.Title("Category"), Ui.Text("Split across categories. Change the split on the PC."));
        else
        {
            var picker = new Picker { Title = "Category", ItemsSource = _cats.Select(c => c.Name).Prepend("— Uncategorized —").ToList() };
            picker.SelectedIndex = t.CategoryId is { } id ? _cats.FindIndex(c => c.Id == id) + 1 : 0;
            picker.SelectedIndexChanged += async (_, _) => await SetCategory(picker.SelectedIndex);
            category = Ui.Card(Ui.Title("Category"), picker,
                t.NeedsReview ? Ui.Text("Needs a check: pick the right category to confirm it.", Fmt.Bad, size: 13) : null);
        }

        var files = Ui.Card(Ui.Title($"Receipts ({receipts.Count})"));
        var stack = (VerticalStackLayout)files.Content!;
        foreach (var r in receipts)
        {
            var open = new Button { Text = $"Open {r.FileName}", Style = (Style)Application.Current!.Resources["SecondaryButton"] };
            open.Clicked += async (_, _) => await Open(r);
            var remove = new Button { Text = "Remove", BackgroundColor = Colors.Transparent, TextColor = Fmt.Bad };
            remove.Clicked += async (_, _) => await Remove(r);
            var row = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 6 };
            row.Add(open, 0);
            row.Add(remove, 1);
            stack.Add(row);
        }
        var photo = new Button { Text = "Take a photo" };
        photo.Clicked += async (_, _) => await AddPhoto();
        var pick = new Button { Text = "Choose a photo or file", Style = (Style)Application.Current!.Resources["SecondaryButton"] };
        pick.Clicked += async (_, _) => await AddFile();
        stack.Add(new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)], ColumnSpacing = 8, Children = { photo } });
        ((Grid)stack[^1]).Add(pick, 1);

        return [details, category, files];
    }

    async Task SetCategory(int index)
    {
        if (_tx is not { } t) return;
        int? id = index <= 0 ? null : _cats[index - 1].Id;
        try
        {
            var res = await Api.PutAsync<SetCategoryResponse>($"api/transactions/{t.Id}/category", new { categoryId = id });
            _tx = t with { CategoryId = id, Category = id is null ? null : _cats[index - 1].Name, NeedsReview = id is null };
            // As on the PC, every transaction from the merchant gets the category.
            if (res.AlsoUpdated > 0)
                await DisplayAlert("Category set", $"Also set on {res.AlsoUpdated} other {res.Merchant} transaction(s), so they all match. Undo it on the PC if that was a one-off.", "OK");
        }
        catch (ApiException ex) { await DisplayAlert("Couldn't save", ex.Message, "OK"); }
    }

    async Task AddPhoto()
    {
        if (!MediaPicker.Default.IsCaptureSupported) { await AddFile(); return; }
        try
        {
            if (await MediaPicker.Default.CapturePhotoAsync() is { } photo) await Upload(photo);
        }
        catch (PermissionException) { await DisplayAlert("Camera", "Allow camera access for Budget in your phone's settings to take receipt photos.", "OK"); }
    }

    async Task AddFile()
    {
        var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Choose a receipt" });
        if (file is not null) await Upload(file);
    }

    async Task Upload(FileResult file)
    {
        if (_tx is not { } t) return;
        try
        {
            await using var stream = await file.OpenReadAsync();
            await Api.UploadReceiptAsync(t.Id, stream, file.FileName, string.IsNullOrEmpty(file.ContentType) ? "application/octet-stream" : file.ContentType);
            _tx = t with { Receipts = t.Receipts + 1 };
            await LoadAsync();
        }
        catch (ApiException ex) { await DisplayAlert("Couldn't upload", ex.Message, "OK"); }
    }

    async Task Open(ReceiptDto r)
    {
        try
        {
            var path = await Api.DownloadReceiptAsync(r);
            await Launcher.Default.OpenAsync(new OpenFileRequest(r.FileName, new ReadOnlyFile(path, r.ContentType)));
        }
        catch (ApiException ex) { await DisplayAlert("Couldn't open", ex.Message, "OK"); }
    }

    async Task Remove(ReceiptDto r)
    {
        if (!await DisplayAlert("Remove receipt?", r.FileName, "Remove", "Cancel")) return;
        try
        {
            await Api.DeleteAsync($"api/receipts/{r.Id}");
            await LoadAsync();
        }
        catch (ApiException ex) { await DisplayAlert("Couldn't remove", ex.Message, "OK"); }
    }
}
