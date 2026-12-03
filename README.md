# GigabyteLed – lekki zamiennik Gigabyte Control Center (AORUS 16X 9KG)

Steruje podświetleniem klawiatury i lightbara, ustawia limit ładowania baterii
i pokazuje temperatury – bez ciężkiego Gigabyte Control Center (GCC).

## Wymagania

- Laptop **GIGABYTE AORUS 16X 9KG** (2024). Na innych modelach może nie działać albo działać częściowo –
  protokół i polecenia firmware są odczytane z GCC dla tego modelu.
- **Windows 10 lub 11** (64-bit).
- **.NET 8 Desktop Runtime (x64)** – potrzebny tylko konfiguratorowi:
  <https://dotnet.microsoft.com/download/dotnet/8.0> → „.NET Desktop Runtime 8.x” → Windows x64.
  Proces w tle używa .NET Framework 4, który jest wbudowany w Windows.
- **Wyłączone GCC.** Oba programy sterują tymi samymi urządzeniami i nadpisywałyby sobie ustawienia –
  zamknij GCC i wyłącz jego autostart (Menedżer zadań → Aplikacje autostartu).

## Instalacja i uruchomienie

1. Pobierz `GigabyteLed-<wersja>.zip` z zakładki **[Releases](../../releases)**.
2. Rozpakuj do własnego folderu, np. `C:\GigabyteLed`.
   Nie do `C:\Program Files` ani luzem do `C:\` – konfigurator musi móc zapisać tam ustawienia.
3. Uruchom **`GigabyteLedConfig.exe`**, ustaw podświetlenie (zmiany widać od razu) i kliknij **Zapisz**.
4. Włącz **Uruchamiaj przy logowaniu** – Windows raz zapyta o uprawnienia administratora.
   Od tej pory proces w tle (`GigabyteLed.exe`) startuje sam przy każdym logowaniu
   (zadanie `GigabyteLed` w Harmonogramie zadań) i pilnuje ustawień po wybudzeniu i odblokowaniu.

Konfigurator uruchamiasz tylko wtedy, gdy chcesz coś zmienić – w tle działa jedynie mały proces (~8 MB RAM, bez okna).

**Przeniesienie do innego folderu:** najpierw wyłącz „Uruchamiaj przy logowaniu”, przenieś folder,
potem włącz autostart ponownie z nowego miejsca (zadanie zapamiętuje ścieżkę do programu).

**Odinstalowanie:** wyłącz „Uruchamiaj przy logowaniu” i usuń folder.

## Co potrafi

- **Klawiatura i lightbar** – efekty jak w GCC (Statyczny, Pulsowanie, Tęczowa fala, Cykl kolorów,
  RGB, RGB – pulsowanie, RGB – fala, Własne RGB), kolor, jasność, prędkość, kierunek, 3 strefy klawiatury.
  **Synchronizuj z klawiaturą** – lightbar płynie razem z tęczową falą klawiatury (jak „Rainbow Wave” w RGB Sync GCC).
- **Bateria** – limit ładowania: Pełne (100 %), 80 % albo 60 % – te same trzy warianty co w GCC.
  „Bez zmian” zostawia ustawienie zapisane w laptopie. Limit zostaje w laptopie także po wyłączeniu programu.
- **Temperatury** – procesor, karta graficzna, dyski SSD i obroty wentylatorów
  (odświeżane, gdy konfigurator jest otwarty).

Uprawnienia administratora są potrzebne tylko do limitu ładowania i temperatur
(firmware Gigabyte udostępnia je wyłącznie administratorom). Samo podświetlenie działa bez nich.

Projektor z napisem AORUS z tyłu nie ma osobnego sterowania – firmware tego modelu go nie udostępnia.

## Pliki

| Plik | Co to jest |
|---|---|
| `GigabyteLedConfig.exe` | Konfigurator – uruchamiany na życzenie. |
| `GigabyteLed.exe` | Proces w tle – utrzymuje ustawienia. |
| `GigabyteLed.ini` | Ustawienia (tworzy je konfigurator; można edytować ręcznie). |
| `GigabyteLed.log` | Dziennik procesu w tle (max 256 KB) – przydatny, gdy coś nie działa. |

## Wiersz poleceń

```
GigabyteLed.exe run        proces w tle (domyślnie)
GigabyteLed.exe apply      jednorazowo zastosuj GigabyteLed.ini
GigabyteLed.exe status     stan urządzeń i czujników (do GigabyteLed.log)
GigabyteLed.exe stop       zatrzymaj proces w tle
GigabyteLed.exe install    autostart z uprawnieniami administratora (uruchom jako administrator)
GigabyteLed.exe uninstall  usuń autostart i zatrzymaj proces w tle
```

## Budowanie ze źródeł

Wymagany **.NET 8 SDK** (<https://dotnet.microsoft.com/download/dotnet/8.0>). Uruchom `build.cmd` –
oba programy pojawią się w głównym folderze repozytorium.

- `GigabyteLed.exe` – kompilator C# wbudowany w Windows (.NET Framework 4); kod w `src\GigabyteLed.cs`,
  `src\LedCore.cs`, `src\Hardware.cs` musi pozostać zgodny z C# 5.
- `GigabyteLedConfig.exe` – WPF na .NET 8, `src\Configurator\`.

## Jak to działa

- Podświetlenie: kontrolery ITE (USB HID 0414:8005 klawiatura, 0414:8012 lightbar), raporty „feature”
  9 bajtów – protokół odczytany z bibliotek GCC (`KeyboardModel2023.dll`). Opis w nagłówku `src\LedCore.cs`.
- Bateria i czujniki: metody WMI firmware Gigabyte (`root\WMI`, `GB_WMIACPI_Get/Set`), te same co w GCC;
  dyski: Windows Storage WMI. Opis w nagłówku `src\Hardware.cs`.

Projekt niezależny, niezwiązany z GIGABYTE. Używasz na własną odpowiedzialność.
