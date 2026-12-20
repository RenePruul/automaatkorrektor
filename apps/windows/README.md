# Automaatkorrektor Windowsile

Arendusversioon. Kontrollib Notepadis või Firefoxis valitud teksti keelt.

## Kasutamine

Vajalik on Windows 10 või 11, [.NET 10 SDK](https://dotnet.microsoft.com/download)
ja eraldi töötav [Eesti keele tuvastaja](https://github.com/RenePruul/eesti-keele-tuvastaja).

```powershell
dotnet run --project apps/windows/App
```

1. Vali tekst Notepadis või mõnel Firefoxi tekstiväljal, näiteks Gmaili kirjas.
2. Vajuta **Ctrl + Shift + F9** või klõpsa kella kõrval Automaatkorrektori ikoonil.

Vaikimisi kasutatakse kohalikku teenust aadressil `http://127.0.0.1:8000`. Teenust
saab muuta valiku **Seaded → Näita täpsemaid seadeid** all. Teise arvutisse saadetakse
teksti ainult HTTPS-iga ja pärast sinu luba.

Paroolivälju, muudetavuseta teksti ega administraatorina käivitatud rakendusi ei loeta.
Esimene kontroll pärast Firefoxi käivitamist võib võtta paar sekundit.

## Arendamine

```powershell
dotnet test apps/windows/Automaatkorrektor.slnx
```

- `Core` – reeglid, seaded ja keeleteenuse klient, ilma Windowsi liideseta;
- `App` – tegumiriba aken, seaded, kiirklahv ja teksti lugemine;
- `Tests` – `Core`-i testid.
