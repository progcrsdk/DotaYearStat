FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY . .
RUN CSPROJ=$(find . -name "*.csproj" | head -n 1) \
    && echo "Using project: $CSPROJ" \
    && dotnet publish "$CSPROJ" -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app .
EXPOSE 10000
CMD ["sh", "-c", "ASPNETCORE_URLS=http://+:${PORT:-10000} dotnet $(ls *.dll | grep -v -E '^(Microsoft|System)' | head -n 1)"]
