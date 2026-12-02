# ADR-0020: Yüklenen kayıtlar Azure Speech ile yazıya dökülür

- Durum: Kabul edildi · Tarih: 2026-11-23 · ADR-0001 ve ADR-0018'in "varsayılan Groq" kısmının yerini alır; ADR-0014 madde 6'yı tamamlar

## Bağlam
Groq konuşmacı ayırmıyor. Azure yolu (`TRANSCRIBER=azure`) hazırdı, ama varsayılan Groq'tu.

## Karar
1. `docker-compose.yml` ve örnek ayar dosyasında varsayılan `azure` (Ulaş, 2026-11-23). Azure anahtarı olmayan kurulum `TRANSCRIBER=groq` yazar.
2. Koddaki varsayılan (`TranscriberFactory`) Groq kalır; üretim ayarında değer açıkça yazılır.
3. Zoom kayıtları Groq + Zoom'un adlarıyla gider. Özet, ad önerisi ve arşive soru sor Groq'ta kalır.

## Veri kullanımı (2026-11-23'te belgelerden bakıldı)
- Azure Speech: modelleri müşteri verisiyle geliştirilmiyor; hızlı yazıya dökme sesi ve dökümü cevaptan sonra saklamıyor.
- Konuşmacı ayırma ses izini iş bitince atıyor; bu cümle belgede gerçek zamanlı ve toplu kullanım için yazılmış.
- Doğrulanmadı: Azure for Students hesabının bağlı olduğu sözleşme; birden çok kişinin konuştuğu gerçek kayıtla deneme.

## Kaynak
`learn.microsoft.com/azure/ai-services/speech-service/speech-encryption-of-data-at-rest` · `learn.microsoft.com/azure/foundry/responsible-ai/speech-service/speech-to-text/data-privacy-security`
