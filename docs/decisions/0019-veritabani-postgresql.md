# ADR-0019: Veritabanı PostgreSQL

- Durum: Kabul edildi · Tarih: 2026-11-23 · ADR-0006 ve ADR-0009'un SQL Server'a özgü kısımlarının yerini aldı; ADR-0009'un şema ve yetki kararları sürer

## Bağlam
Uygulama ücretsiz ya da çok ucuz bir sunucuda çalışacak (Ulaş, 2026-11-22; `SPEC-barindirma.md`). Bakılan ücretsiz ve ucuz sunucularda PostgreSQL var, SQL Server yok ya da pahalı. Barındırma önerisi ARM sunucu; SQL Server bu Mac'te bile amd64 öykünmesiyle çalışıyordu, PostgreSQL ARM'de doğal çalışıyor. Proje yayında değil ve eldeki veri silinebilirdi.

## Karar
1. **Sağlayıcı:** EF Core `Npgsql.EntityFrameworkCore.PostgreSQL`, arka plan işleri `Hangfire.PostgreSql`, veritabanı günlüğü `Serilog.Sinks.Postgresql.Alternative` (üç paketi Ulaş onayladı). Compose'da resmî `postgres:18` imajı; port yalnız `127.0.0.1:5432`.
2. **Migration'lar baştan:** 14 migration silindi, tek `InitialCreate` var. `Logs` tablosu migration'da kurulur, günlük hedefi tablo kurmaz.
3. **Eşzamanlılık:** `RowVersion` alanı `uint`, PostgreSQL'in `xmin` kolonuna bağlı. Testlerdeki SQLite'ta her kayıtta uygulama yeni değer verir.
4. **Tarihler:** bütün `DateTime` alanları UTC yazılır (`timestamp with time zone`). Geçmiş sayfasının tarih filtresi Türkiye gününe göre (Ulaş, 2026-11-23).
5. **Büyük-küçük harf:** PostgreSQL ayırır, SQL Server ayırmıyordu.
   - Ekip unvanı eskisi gibi ayırmaz: `tr_ci` karşılaştırması (ICU, Türkçe kuralları; `İK` = `ik`, ama `İK` ≠ `IK`).
   - `ZoomUserId` ve Zoom kayıt kimliği birebir eşleşir (Ulaş, 2026-11-23).
   - E-posta araması Identity'nin normalize alanlarından gider, etkilenmez.
6. **Roller:** ADR-0009'daki ayrım sürer. Süper kullanıcı `postgres` yalnız `db-init` ve `db-readonly`'de; `briefyn_migrator` şema sahibi; `briefyn_app` yalnız okur/yazar (varsayılan yetkiler Hangfire'ın `hangfire` şemasını da kapsar). `briefyn_okur` kolon düzeyinde okur: `AspNetUsers`'ın `PasswordHash`, `SecurityStamp`, `ConcurrencyStamp` kolonları ve `AspNetUserTokens` kapalı.
7. **Silme bağları değişmedi:** kullanıcıya, unvana ve seriye giden bağlar yine zincirleme değil. SQL Server'ın "birden çok zincirleme yol" sınırı artık yok; bağlar unvan ya da seri silinince üyeleri ve toplantıları silmemek için böyle kalır.
8. **Testler:** takım SQLite'ta kalır. SQLite'ın deneyemediği davranışlar `MeetingWeb.Tests/Postgres/`'te gerçek PostgreSQL'de koşar: yerelde `BRIEFYN_PG_TEST` yoksa atlanmış görünür, CI'da her zaman koşar.

## Değerlendirilen diğer yollar
- **SQL Server'da kalmak:** bakılan ucuz sunuculara uymuyor, ARM'de öykünme istiyor.
- **Neon, Supabase, Render ücretsiz planları:** kullanılmayınca uyuyor ya da duruyor; Hangfire veritabanını sürekli yokluyor (tahmin, denenmedi; `SPEC-barindirma.md`). Bu yüzden PostgreSQL uygulamayla aynı yığında çalışır.
- **Testcontainers:** yeni paket gerektirdiği için alınmadı; CI'daki servis kapsayıcısı yetiyor.

## Sonuçlar
- Veri sıfırdan başladı. SQL Server yedeği: `~/Yedekler/briefyn-db-2026-11-23/BriefynDB.bak` (12 MB; 2026-11-23'te geçici kapsayıcıda geri yüklendi: 33 tablo, 4 kullanıcı, 8 toplantı). SQL Server birimi ve imajı silindi (Ulaş, 2026-11-23); yedeği açmak için imaj yeniden indirilir.
- Yalnız PostgreSQL'de çıkan bir hata SQLite takımında görünmez. Sağlayıcıya özgü yeni davranış (ham SQL, kısıt, karşılaştırma kuralı, yetki) `Postgres/` grubuna test ister.
- Filtre ve ham SQL'de tablo ve kolon adları çift tırnaklı yazılır; aynı metin SQLite'ta da çalışır.
- `migrate` Hangfire'ı kuramazsa hata verip çıkar (`AllowDegradedModeWithoutStorage = false`); yoksa web eksik şemayla başlardı.

## Kaynak
`SPEC-postgres.md` · `tasks/postgres/todo.md` · `SPEC-barindirma.md`
