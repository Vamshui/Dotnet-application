# Spice Route – Food Ordering Website (.NET 8)

Three-tier app, mirroring the reference architecture:

| Service    | Tech                     | Port                | Config         |
|------------|--------------------------|---------------------|----------------|
| `frontend` | ASP.NET Core Razor Pages | 8080 (public: 5080) | `API_URL`      |
| `api`      | ASP.NET Core Minimal API | 4000 (private)      | `DATABASE_URL` |
| `db`       | `postgres:17-alpine`     | 5432 (private)      | -              |

## Run

```bash
docker compose up -d --build
```

Open http://localhost:5080

## API endpoints

- `GET /api/menu?category=` – list menu items
- `GET /api/menu/{id}` – single item
- `POST /api/orders` – place an order (`customerName`, `phone`, `address`, `items[]`)
- `GET /api/orders/{id}` – order status
- `GET /health`

The API creates the tables and seeds the menu on first start.