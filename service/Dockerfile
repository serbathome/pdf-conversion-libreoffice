# syntax=docker/dockerfile:1

# ---- Build stage ------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY PdfConversion.Container.csproj ./
RUN dotnet restore PdfConversion.Container.csproj

COPY . ./
RUN dotnet publish PdfConversion.Container.csproj -c Release -o /app

# ---- Runtime stage ----------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080 \
    HOME=/tmp \
    SofficePath=/usr/bin/soffice

# LibreOffice headless + fonts for faithful Office rendering.
RUN apt-get update \
    && apt-get install -y --no-install-recommends \
        libreoffice-writer \
        libreoffice-calc \
        libreoffice-impress \
        fonts-liberation \
        fonts-dejavu \
        fontconfig \
    && fc-cache -f \
    && apt-get clean \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app ./
EXPOSE 8080

ENTRYPOINT ["dotnet", "PdfConversion.Container.dll"]
