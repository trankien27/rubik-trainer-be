# rubik-trainer-be

Backend `.NET 10 Web API + SignalR + EF Core (PostgreSQL)` cho ứng dụng **RubikTrainer** (WCA 3x3x3 Timer, Ao5/Ao12 Stats, Personal & Global Leaderboards, Solo 1v1 Realtime).

## Chạy local
1. Cấu hình `ConnectionStrings:DefaultConnection` trong `RubikTrainer.Api/appsettings.json` (hoặc biến môi trường).
2. Chạy API:
   ```bash
   cd RubikTrainer.Api
   dotnet run
   ```

## Deploy Fly.io
```bash
fly apps create rubiktrainer-api
fly secrets set ConnectionStrings__DefaultConnection="..." Jwt__Key="..." Cors__Origins__0="https://your-fe.vercel.app"
fly deploy
```
