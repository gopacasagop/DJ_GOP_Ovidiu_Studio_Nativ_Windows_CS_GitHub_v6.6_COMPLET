# DJ GOP Ovidiu Studio Profesional v5.5 (Nativ Windows)

**Creat și dezvoltat de GOP Ovidiu — Decembrie 2026**  
Consolă profesională de mixare și redare audio 100% nativă Windows (C# .NET 8 / WPF + WinForms / WASAPI), cu **Mixer Digital Profesional** complet integrat și **culori sincronizate bidirecțional per placă de sunet**.

## Reparații și noutăți în v5.5
- **Mixer detașat (`⧉ Mare`) reparat complet:** am rezolvat bug-ul de scalare/docking dintre WPF `WindowsFormsHost` și WinForms (`AutoScaleMode = None`, forțare `DockStyle.Fill` și recalculare `SplitterDistance` la afișare). Nu mai apare zona neagră, bara de titlu nu se mai suprapune, iar **ambele rânduri (Intrări sus + Ieșiri jos)** se văd complet.
- **Liste (dropdown-uri) cu plăci de sunet lățite automat:** toate meniurile de selecție (`A:`, `B:`, `MASTER`, `CĂȘTI`, `Temă`, `Stil VU`) își calculează automat lățimea listei deschise ca să poți citi **tot numele** fiecărei plăci de sunet și aplicații (fără tăieri).
- **Culori sincronizate bidirecțional Player ↔ Mixer (per placă de sunet):**
  - Fiecare sursă de pe player (**Master**, **P1**, **P2**, **P3 Jingles**, **Pad-uri**, **Playlist**) are un pătrățel colorat cu toate cele **20 de culori** din mixer.
  - Când schimbi culoarea pe **P1** (sau orice alt player), se schimbă automat culoarea pe **placa de sunet** selectată pentru el în **Mixer** (și pe oricare alt player care folosește aceeași placă).
  - Invers: când schimbi culoarea unei **plăci de sunet din Mixer**, se actualizează instant culorile, chenarele, waveform-ul și pulsarea pe playerul legat de acea placă (inclusiv slider-ul Auto-Mix).
  - Când muți un player pe o altă placă de sunet, preia automat culoarea acelei plăci.
- **Integrare vizuală unitară:** Mixerul folosește aceeași paletă închisă ca Studio (`#070B14`, `#111627`), iar barele se aranjează automat (`WrapContents = true`) fără să taie butoanele.
