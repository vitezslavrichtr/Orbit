# Jak spolu pracujeme na Orbitu (Vítězslav + Ondra)

## Princip

**GitHub je jediný zdroj pravdy pro kód.** Ne Google Drive, ne ruční kopírování souborů.
Google Drive složka (`Divinity Studio/Orbit/orbit`) může sloužit jako záloha/sdílení
grafických podkladů (Design, Font, Icons, loga), ale **nikdy se v ní nedělá git práce** —
synchronizace Drive totiž poškozuje `.git` (zapisuje si tam vlastní `desktop.ini` soubory,
které si git plete s referencemi na branch).

Každý pracuje ve své vlastní, lokální, NEsynchronizované složce (typicky
`C:\Users\<jméno>\Desktop\orbit` nebo podobně), naklonované z
[github.com/vitezslavrichtr/Orbit](https://github.com/vitezslavrichtr/Orbit).

## Jednorázové nastavení (udělá se jednou na daném PC)

1. Nainstalovat Git a .NET 8 SDK.
2. Přihlásit GitHub CLI: `gh auth login` (jednorázové přihlášení přes prohlížeč).
3. Naklonovat repo: `git clone https://github.com/vitezslavrichtr/Orbit.git`.
4. V appce (Settings > API Credentials) si zadat **svoje vlastní** API klíče (CSFloat,
   PriceEmpire, atd.) — ty se neukládají do gitu, jsou jen lokálně a šifrovaně na daném PC.

## Běžný pracovní cyklus

### Na začátku KAŽDÉ session
Než se začne cokoliv měnit, stáhnout nejnovější stav:

> **Prompt:** "Stáhni nejnovější verzi z GitHubu (git pull) a stručně mi řekni, co se od
> minule změnilo."

### Během práce
Normálně zadávat úkoly Claude Code jako doteď — žádná změna.

### Na konci KAŽDÉ session (i u malé změny)
> **Prompt:** "Zkontroluj git status, commitni všechny změny s výstižnou zprávou a pushni
> to na GitHub."

### Pro větší/rizikovější změnu (doporučeno, ne povinné)
Menší úpravy klidně rovnou do `main`. U větší feature je lepší mít review bod:

> **Prompt:** "Udělej mi na tuhle změnu branch a otevři pull request, ať to před sloučením
> můžeme zkontrolovat."

### Když nastane merge conflict
V async režimu (každý pracuje v jinou dobu) je to vzácné, ale kdyby:

> **Prompt:** "Mám merge conflict při pullu/mergi, pomoz mi ho vyřešit."

## Pravidla

1. Nikdy needitovat kód přímo přes GitHub.com webový editor — vždy lokálně přes Claude Code.
2. Google Drive složka se pro git operace nepoužívá — jen jako případná záloha assetů.
3. API klíče (CSFloat, PriceEmpire, Waxpeer, CSMarketAPI...) si zadává každý sám lokálně,
   nikdy se necommitují ani nesdílí.
4. Než začneš — pullni. Než skončíš — pushni.
