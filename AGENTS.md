# Briefyn AI

## Önce oku
- `Backlog.md`: sıradaki iş buradan seçilir, biten madde çıkarılır; maddeye numarasıyla değil adıyla atıf yapılır.

## Çalıştırma ve test
- Doğrulama: `npm run css:build`, `dotnet format Briefyn.slnx --verify-no-changes`, `dotnet test MeetingWeb.Tests`. CI aynısını koşar; commit öncesi kontrol yok.
- Veritabanına bakmak: `docker compose exec db psql -U postgres -d briefyn` (kapsayıcı içinde parolasız). Tarayıcıyla denemede her koşu kendi geçici hesabını açar; kalıcı test hesabı ve kayıtlı oturum dosyası tutulmaz.

## Proje kararları
- Yeni sayfa mantığı `Services/`'e; sayfalardaki doğrudan veritabanı sorguları örnek alınmaz.
- Kullanıcıya görünen metinde teknik terim yok; sade Türkçe.
- AI sağlayıcısını değiştirmek Ulaş'ın onayıyla; yerel model sunucuya kurulmaz. Toplantı verisi hiçbir sağlayıcıyla eğitim için paylaşılmaz, saklanmaz.
