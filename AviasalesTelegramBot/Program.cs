using System.Text.Json;
using Telegram.Bot;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace AviasalesTelegramBot
{
    public class AviasalesResponse
    {
        public bool success { get; set; }
        public List<FlightData> data { get; set; }
    }

    public class FlightData
    {
        public string origin { get; set; }
        public string destination { get; set; }
        public int price { get; set; }
        public string airline { get; set; }
        public string departure_at { get; set; }
        public int transfers { get; set; }
        public string link { get; set; }
    }
    
    public class CityAutocomplete
    {
        public string code { get; set; }
    }
    public class UserState
    {
        public string Step { get; set; } = "";
        public string Origin { get; set; } = "";
        public string Destination { get; set; } = "";
        public int SelectedYear { get; set; } = DateTime.Now.Year;
        public List<string> SearchHistory { get; set; } = new List<string>();
    }

    class Program
    {
        private static readonly string BOT_TOKEN = "8251629830:AAEhSdHdC3HnTE-HLMpc-8MTCaXtdgJsOqQ";
        private static readonly string AVIASALES_TOKEN = "ab9c7252c68df489aadbc45f3bcfa7b1";
        private static readonly HttpClient httpClient = new HttpClient();
        private static Dictionary<long, UserState> userStates = new Dictionary<long, UserState>();

        static async Task Main(string[] args)
        {
            var bot = new TelegramBotClient(BOT_TOKEN);

            using var cts = new CancellationTokenSource();

            var receiverOptions = new ReceiverOptions
            {
                AllowedUpdates = Array.Empty<UpdateType>()
            };

            bot.StartReceiving(
                updateHandler: HandleUpdateAsync,
                errorHandler: HandlePollingErrorAsync,
                receiverOptions: receiverOptions,
                cancellationToken: cts.Token
            );

            var me = await bot.GetMe();
            Console.WriteLine($"Бот @{me.Username} запущен. Нажмите Enter для остановки...");
            Console.ReadLine();

            cts.Cancel();
        }

        static async Task HandleUpdateAsync(ITelegramBotClient bot, Update update, CancellationToken ct)
        {
            if (update.Type == UpdateType.Message && update.Message?.Text != null)
            {
                await HandleMessageAsync(bot, update.Message);
            }
            else if (update.Type == UpdateType.CallbackQuery)
            {
                await HandleCallbackQueryAsync(bot, update.CallbackQuery);
            }
        }

        static async Task HandleMessageAsync(ITelegramBotClient bot, Message message)
        {
            var chatId = message.Chat.Id;
            var text = message.Text;

            if (!userStates.ContainsKey(chatId))
            {
                userStates[chatId] = new UserState();
            }

            var state = userStates[chatId];

            if (text.StartsWith("/"))
            {
                switch (text.ToLower())
                {
                    case "/start":
                        await bot.SendMessage(
                            chatId,
                            "Добро пожаловать в бот поиска дешевых авиабилетов!\n\n" +
                            "Используйте /help для просмотра доступных команд."
                        );
                        state.Step = "";
                        break;

                    case "/help":
                        await bot.SendMessage(
                            chatId,
                            "Доступные команды:\n\n" +
                            "/start - начать работу с ботом\n" +
                            "/help - показать список команд\n" +
                            "/search - найти дешевые авиабилеты\n" +
                            "/history - показать последние 10 поисковых запросов"
                        );
                        break;

                    case "/search":
                        state.Step = "waiting_origin";
                        await bot.SendMessage(
                            chatId,
                            "Введите город отправления (например: Сургут):\n\n"
                        );
                        break;

                    case "/history":
                        if (state.SearchHistory.Count == 0)
                        {
                            await bot.SendMessage(chatId, "История поиска пуста.");
                        }
                        else
                        {
                            var history = string.Join("\n", state.SearchHistory.TakeLast(10).Select((h, i) => $"{i + 1}. {h}"));
                            await bot.SendMessage(chatId, $"Последние поисковые запросы:\n\n{history}");
                        }
                        break;

                    default:
                        await bot.SendMessage(chatId, "Неизвестная команда. Используйте /help для просмотра доступных команд.");
                        break;
                }
            }
            else
            {
                await HandleUserInputAsync(bot, chatId, text, state);
            }
        }

        static async Task HandleUserInputAsync(ITelegramBotClient bot, long chatId, string text, UserState state)
        {
            switch (state.Step)
            {
                case "waiting_origin":
                    var originCode = await GetIataCodeFromCity(text);

                    if (string.IsNullOrEmpty(originCode))
                    {
                        await bot.SendMessage(
                            chatId,
                            "Город не найден. Попробуйте снова:\n"
                        );
                        return;
                    }

                    state.Origin = originCode;
                    state.Step = "waiting_destination";
                    await bot.SendMessage(
                        chatId,
                        $"Город отправления: {originCode}\n\n" +
                        "Введите город прибытия (например: Сочи):"
                    );
                    break;

                case "waiting_destination":
                    var destinationCode = await GetIataCodeFromCity(text);

                    if (string.IsNullOrEmpty(destinationCode))
                    {
                        await bot.SendMessage(
                            chatId,
                            "Город не найден. Попробуйте снова:\n"
                        );
                        return;
                    }

                    state.Destination = destinationCode;
                    state.Step = "";
                    state.SelectedYear = DateTime.Now.Year;

                    var keyboard = CreateYearMonthKeyboard(state.SelectedYear);

                    await bot.SendMessage(
                        chatId,
                        $"Город назначения: {destinationCode}\n\n" +
                        $"Выберите год и месяц вылета:\n\n" +
                        $"Маршрут: {state.Origin} → {state.Destination}",
                        replyMarkup: keyboard
                    );
                    break;

                case "waiting_custom_date":
                    state.Step = "";
                    await SearchFlightsAsync(bot, chatId, state, text);
                    break;
            }
        }

        static async Task<string> GetIataCodeFromCity(string input)
        {
            try
            {
                var url = $"https://autocomplete.travelpayouts.com/places2?term={Uri.EscapeDataString(input)}&locale=ru&types[]=city";
                var response = await httpClient.GetStringAsync(url);

                var cities = JsonSerializer.Deserialize<List<CityAutocomplete>>(response);

                if (cities != null && cities.Count > 0)
                {
                    return cities[0].code;
                }
            }
            catch
            {
                
            }

            return null;
        }

        static async Task HandleCallbackQueryAsync(ITelegramBotClient bot, CallbackQuery query)
        {
            var chatId = query.Message.Chat.Id;
            var data = query.Data;

            if (!userStates.ContainsKey(chatId))
            {
                userStates[chatId] = new UserState();
            }

            var state = userStates[chatId];

            await bot.AnswerCallbackQuery(query.Id);

            if (data.StartsWith("year_"))
            {
                var yearAction = data.Substring(5);

                if (yearAction == "prev")
                {
                    state.SelectedYear--;
                    if (state.SelectedYear < DateTime.Now.Year)
                        state.SelectedYear = DateTime.Now.Year;

                    var keyboard = CreateYearMonthKeyboard(state.SelectedYear);
                    await bot.EditMessageReplyMarkup(
                        chatId,
                        query.Message.MessageId,
                        replyMarkup: keyboard
                    );
                }
                else if (yearAction == "next")
                {
                    state.SelectedYear++;
                    if (state.SelectedYear > DateTime.Now.Year + 2)
                        state.SelectedYear = DateTime.Now.Year + 2;

                    var keyboard = CreateYearMonthKeyboard(state.SelectedYear);
                    await bot.EditMessageReplyMarkup(
                        chatId,
                        query.Message.MessageId,
                        replyMarkup: keyboard
                    );
                }
            }
            else if (data.StartsWith("month_"))
            {
                if (data == "month_disabled")
                {
                    return;
                }

                var monthYear = data.Substring(6).Split('_');
                var month = monthYear[0];
                var year = int.Parse(monthYear[1]);

                var date = $"{year}-{month}";
                await SearchFlightsAsync(bot, chatId, state, date);
            }
            else if (data == "custom_date")
            {
                state.Step = "waiting_custom_date";
                await bot.SendMessage(
                    chatId,
                    "Введите дату в формате ГГГГ-ММ-ДД (например: 2025-06-15):"
                );
            }
        }

        static InlineKeyboardMarkup CreateYearMonthKeyboard(int year)
        {
            var now = DateTime.Now;
            var currentYear = now.Year;
            var currentMonth = now.Month;

            var buttons = new List<InlineKeyboardButton[]>();

            var yearButtons = new List<InlineKeyboardButton>();

            if (year > currentYear)
            {
                yearButtons.Add(InlineKeyboardButton.WithCallbackData("Назад", "year_prev"));
            }
            else
            {
                yearButtons.Add(InlineKeyboardButton.WithCallbackData("  ", "year_disabled"));
            }

            yearButtons.Add(InlineKeyboardButton.WithCallbackData($"{year} год", "year_current"));

            if (year < currentYear + 2)
            {
                yearButtons.Add(InlineKeyboardButton.WithCallbackData("Вперед", "year_next"));
            }
            else
            {
                yearButtons.Add(InlineKeyboardButton.WithCallbackData("  ", "year_disabled"));
            }

            buttons.Add(yearButtons.ToArray());

            var monthNames = new[]
            {
                "Январь", "Февраль", "Март", "Апрель", "Май", "Июнь",
                "Июль", "Август", "Сентябрь", "Октябрь", "Ноябрь", "Декабрь"
            };

            for (int i = 0; i < 12; i += 3)
            {
                var row = new List<InlineKeyboardButton>();
                for (int j = 0; j < 3 && i + j < 12; j++)
                {
                    var monthIndex = i + j + 1;
                    var monthStr = monthIndex.ToString("D2");

                    bool isPast = year == currentYear && monthIndex < currentMonth;
                    string buttonText = monthNames[i + j];

                    var callbackData = isPast ? "month_disabled" : $"month_{monthStr}_{year}";

                    row.Add(InlineKeyboardButton.WithCallbackData(buttonText, callbackData));
                }
                buttons.Add(row.ToArray());
            }

            buttons.Add(new[]
            {
                InlineKeyboardButton.WithCallbackData("Ввести конкретную дату", "custom_date")
            });

            return new InlineKeyboardMarkup(buttons);
        }

        static async Task SearchFlightsAsync(ITelegramBotClient bot, long chatId, UserState state, string date)
        {
            try
            {
                await bot.SendMessage(chatId, "Поиск дешевых билетов...");

                state.SearchHistory.Add($"{state.Origin} → {state.Destination} ({date})");

                var url = $"https://api.travelpayouts.com/aviasales/v3/prices_for_dates?" +
                          $"origin={state.Origin}&destination={state.Destination}&departure_at={date}" +
                          $"&currency=rub&sorting=price&direct=false&limit=3";

                var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Add("X-Access-Token", AVIASALES_TOKEN);

                var httpResponse = await httpClient.SendAsync(request);
                var responseBody = await httpResponse.Content.ReadAsStringAsync();

                if (!httpResponse.IsSuccessStatusCode)
                {
                    await bot.SendMessage(
                        chatId,
                        $"Ошибка API: {httpResponse.StatusCode}\n" +
                        $"Детали: {responseBody}"
                    );
                    return;
                }

                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                };

                var result = JsonSerializer.Deserialize<AviasalesResponse>(responseBody, options);

                if (result?.success == true && result.data != null && result.data.Count > 0)
                {
                    var flights = result.data.OrderBy(f => f.price).Take(3).ToList();

                    await bot.SendMessage(
                        chatId,
                        $"Найдено {flights.Count} дешевых рейсов:\n"
                    );

                    foreach (var flight in flights)
                    {
                        var departureDate = DateTime.Parse(flight.departure_at);

                        string searchUrl = flight.link.StartsWith("http") ? flight.link : $"https://www.aviasales.ru{flight.link}";

                        var keyboard = new InlineKeyboardMarkup(new[]
                        {
                            InlineKeyboardButton.WithUrl("Купить билет", searchUrl)
                        });

                        var transfersText = flight.transfers == 0 ? "Прямой рейс" : $"{flight.transfers}";

                        var message = $"Цена: {flight.price} руб.\n" +
                                      $"Маршрут: {flight.origin} → {flight.destination}\n" +
                                      $"Вылет: {departureDate:dd.MM.yyyy HH:mm}\n" +
                                      $"Авиакомпания: {flight.airline}\n" +
                                      $"Пересадок: {transfersText}";

                        await bot.SendMessage(
                            chatId,
                            message,
                            replyMarkup: keyboard
                        );
                    }
                }
                else
                {
                    await bot.SendMessage(
                        chatId,
                        "К сожалению, билеты не найдены"
                    );
                }
            }
            catch (Exception ex)
            {
                await bot.SendMessage(
                    chatId,
                    $"Произошла ошибка при поиске билетов: {ex.Message}"
                );
            }
        }

        static Task HandlePollingErrorAsync(ITelegramBotClient bot, Exception ex, CancellationToken ct)
        {
            Console.WriteLine($"Ошибка: {ex.Message}");
            return Task.CompletedTask;
        }
    }
}