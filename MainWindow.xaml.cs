using System.IO;
using System.Text;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PdfSharpDocument = PdfSharp.Pdf.PdfDocument;
using PdfPigDocument = UglyToad.PdfPig.PdfDocument;
using UglyToad.PdfPig;

namespace FinancePlanner
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        private string mCachedPdfText = string.Empty;
        private GeminiChatService? mChatService;

        private TextBlock StatusText => (TextBlock)FindName("UploadStatusText");
        private DatePicker StartDate => (DatePicker)FindName("StartDatePicker");
        private DatePicker EndDate => (DatePicker)FindName("EndDatePicker");
        private TextBlock EvaluationStatus => (TextBlock)FindName("EvaluationStatusText");
        private Border ChatPanelElement => (Border)FindName("ChatPanel");
        private StackPanel ChatMessages => (StackPanel)FindName("ChatMessagesPanel");
        private TextBox ChatInput => (TextBox)FindName("ChatInputTextBox");
        private Button SendButton => (Button)FindName("SendInstructionButton");

        public MainWindow()
        {
            InitializeComponent();
        }

        private void ChoosePdfButton_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog fileDialog = new()
            {
                Filter = "PDF files (*.pdf)|*.pdf",
                Title = "Choose a PDF statement"
            };

            if (fileDialog.ShowDialog() == true)
            {
                OpenSelectedPdf(fileDialog.FileName);
            }
        }

        private void UploadArea_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = HasPdfFile(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void UploadArea_Drop(object sender, DragEventArgs e)
        {
            if (!HasPdfFile(e.Data))
            {
                StatusText.Text = "Please drop a PDF file.";
                return;
            }

            string[] droppedFiles = (string[])e.Data.GetData(DataFormats.FileDrop);
            OpenSelectedPdf(droppedFiles[0]);
            e.Handled = true;
        }

        private bool HasPdfFile(IDataObject data)
        {
            if (!data.GetDataPresent(DataFormats.FileDrop))
            {
                return false;
            }

            string[] droppedFiles = (string[])data.GetData(DataFormats.FileDrop);
            return droppedFiles.Length > 0 && Path.GetExtension(droppedFiles[0]).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
        }

        private void OpenSelectedPdf(string filePath)
        {
            if (!Path.GetExtension(filePath).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                StatusText.Text = "Please choose a PDF file.";
                return;
            }

            string? pdfPassword = null;
            if (TryOpenPdf(filePath, null))
            {
                CacheAndShowPdf(filePath, pdfPassword);
                return;
            }

            PasswordDialog passwordDialog = new()
            {
                Owner = this
            };

            if (passwordDialog.ShowDialog() != true)
            {
                StatusText.Text = "PDF opening cancelled.";
                return;
            }

            pdfPassword = passwordDialog.PasswordValue;
            if (TryOpenPdf(filePath, pdfPassword))
            {
                CacheAndShowPdf(filePath, pdfPassword);
                return;
            }

            StatusText.Text = "The PDF password was incorrect or the file could not be opened.";
        }

        private void CacheAndShowPdf(string filePath, string? password)
        {
            try
            {
                mCachedPdfText = ExtractPdfText(filePath, password);
                StatusText.Text = $"Read: {Path.GetFileName(filePath)}";
                ChatPanelElement.Visibility = Visibility.Visible;
                ChatMessages.Children.Clear();
                AppendChatMessage("Assistant", mCachedPdfText.Length == 0
                    ? "The PDF was opened, but it does not contain extractable text. OCR support can be added later."
                    : "The PDF is ready. What would you like me to do with it?");
            }
            catch (Exception exception)
            {
                StatusText.Text = $"The PDF opened, but its text could not be read: {exception.Message}";
            }
        }

        private string ExtractPdfText(string filePath, string? password)
        {
            ParsingOptions parsingOptions = new();
            if (password is not null)
            {
                parsingOptions.Password = password;
            }

            StringBuilder textBuilder = new();
            using PdfPigDocument pdfDocument = password is null
                ? PdfPigDocument.Open(filePath)
                : PdfPigDocument.Open(filePath, parsingOptions);

            foreach (var page in pdfDocument.GetPages())
            {
                textBuilder.AppendLine(page.Text);
            }

            return textBuilder.ToString().Trim();
        }

        private bool TryOpenPdf(string filePath, string? password)
        {
            try
            {
                using PdfSharpDocument pdfDocument = password is null
                    ? PdfReader.Open(filePath, PdfDocumentOpenMode.Import)
                    : PdfReader.Open(filePath, password, PdfDocumentOpenMode.Import);

                return true;
            }
            catch (PdfReaderException)
            {
                // PDFsharp is used as the first validation attempt, but it rejects
                // some otherwise readable PDFs (for example, with "Token '' was not
                // expected"). Use PdfPig as the compatibility fallback. If the PDF
                // is encrypted, PdfPig also fails here and the existing password
                // dialog flow remains intact.
                return CanOpenWithPdfPig(filePath, password);
            }
        }

        private bool CanOpenWithPdfPig(string filePath, string? password)
        {
            try
            {
                ParsingOptions mParsingOptions = new();
                if (password is not null)
                {
                    mParsingOptions.Password = password;
                }

                using PdfPigDocument mPdfDocument = password is null
                    ? PdfPigDocument.Open(filePath)
                    : PdfPigDocument.Open(filePath, mParsingOptions);

                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private async void SendInstructionButton_Click(object sender, RoutedEventArgs e)
        {
            await SendInstructionAsync();
        }

        private async void ChatInputTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                await SendInstructionAsync();
            }
        }

        private async Task SendInstructionAsync()
        {
            string instruction = ChatInput.Text.Trim();
            if (instruction.Length == 0)
            {
                return;
            }

            AppendChatMessage("You", instruction);
            ChatInput.Clear();
            SendButton.IsEnabled = false;

            try
            {
                mChatService ??= new GeminiChatService();
                string response = await mChatService.GetResponseAsync(mCachedPdfText, instruction);
                AppendChatMessage("Assistant", response);
            }
            catch (Exception exception)
            {
                AppendChatMessage("Assistant", $"Unable to process the instruction: {exception.Message}");
            }
            finally
            {
                SendButton.IsEnabled = true;
                ChatInput.Focus();
            }
        }

        private void AppendChatMessage(string speaker, string message)
        {
            TextBlock chatMessage = new()
            {
                Margin = new Thickness(0, 0, 0, 14),
                Text = $"{speaker}: {message}",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 14,
                Foreground = System.Windows.Media.Brushes.DarkSlateGray
            };

            ChatMessages.Children.Add(chatMessage);
        }

        private void EvaluationDatePicker_SelectedDateChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateEvaluationPeriodStatus();
        }

        private void UpdateEvaluationPeriodStatus()
        {
            DateTime? startDate = StartDate.SelectedDate;
            DateTime? endDate = EndDate.SelectedDate;

            if (!startDate.HasValue || !endDate.HasValue)
            {
                EvaluationStatus.Text = "Select a start and end date";
                return;
            }

            if (endDate.Value < startDate.Value)
            {
                EvaluationStatus.Text = "The end date must be on or after the start date.";
                return;
            }

            EvaluationStatus.Text = $"Evaluation: {startDate.Value:d} - {endDate.Value:d}";
        }
    }
}