using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Abstractions.Services;
using FurpaMerkezApi.Application.Modules.AyarIslemleri.Ayarlar;
using FurpaMerkezApi.Application.Modules.AyarIslemleri.Soforler;
using FurpaMerkezApi.Application.Modules.AyarIslemleri.TerminalCihazlari;
using FurpaMerkezApi.Application.Modules.AyarIslemleri.VeritabaniIzleme;
using FurpaMerkezApi.Application.Modules.AyarIslemleri.YeniKasaYonetimi;
using FurpaMerkezApi.Application.Modules.AyarIslemleri.YeniKasaYonetimi.Interfaces;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.YeniKasaYonetimi;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.ProductCustomerSuggestions;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.ProductLatestTag;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.ProductAvailability;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.ResolveBarcode;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.SearchCustomers;
using FurpaMerkezApi.Application.Modules.DuzeltmeIslemleri.MikroEvrakDuzenleme;
using FurpaMerkezApi.Application.Modules.OperasyonIslemleri.AxataDepoOperasyonlari;
using FurpaMerkezApi.Infrastructure.Modules.OperasyonIslemleri.AxataDepoOperasyonlari;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.Hks;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.PosMuhasebeAktarimi;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.UyumsoftServisleri;
using FurpaMerkezApi.Application.Modules.FaturaIslemleri.FaturaGonderimi;
using FurpaMerkezApi.Application.Modules.FaturaIslemleri.FaturaGoruntuleme;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.SearchProducts;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.SearchWarehouses;
using FurpaMerkezApi.Application.Modules.GreenGrocer.ProductCases;
using FurpaMerkezApi.Application.Modules.GreenGrocer.Operations;
using FurpaMerkezApi.Application.Modules.GreenGrocer.Reports;
using FurpaMerkezApi.Application.Modules.Home.DepoOncelikleri;
using FurpaMerkezApi.Application.Modules.IadeIslemleri.DepoIadeleri.Create;
using FurpaMerkezApi.Application.Modules.IadeIslemleri.DepoIadeleri.Detail;
using FurpaMerkezApi.Application.Modules.IadeIslemleri.DepoIadeleri.EligibleProducts;
using FurpaMerkezApi.Application.Modules.IadeIslemleri.DepoIadeleri.List;
using FurpaMerkezApi.Application.Modules.IadeIslemleri.FirmaIadeleri.Create;
using FurpaMerkezApi.Application.Modules.IadeIslemleri.FirmaIadeleri.Detail;
using FurpaMerkezApi.Application.Modules.IadeIslemleri.FirmaIadeleri.List;
using FurpaMerkezApi.Application.Modules.MalKabulIslemleri.DepoMalKabulleri.Detail;
using FurpaMerkezApi.Application.Modules.MalKabulIslemleri.DepoMalKabulleri.List;
using FurpaMerkezApi.Application.Modules.MalKabulIslemleri.FirmaMalKabulleri.Detail;
using FurpaMerkezApi.Application.Modules.MalKabulIslemleri.FirmaMalKabulleri.List;
using FurpaMerkezApi.Application.Modules.MalKabulIslemleri.MalKabulFarklari;
using FurpaMerkezApi.Application.Modules.MalKabulIslemleri.Common.EIrsaliyeLookup;
using FurpaMerkezApi.Application.Modules.MalKabulIslemleri.MalKabuller.Accept;
using FurpaMerkezApi.Application.Modules.MalKabulIslemleri.MalKabuller.CompanyReceiving;
using FurpaMerkezApi.Application.Modules.MalKabulIslemleri.MalKabuller.CompanyReceiving.Offline;
using FurpaMerkezApi.Application.Modules.MobileSync.CustomerCatalog;
using FurpaMerkezApi.Application.Modules.MobileSync.ProductPriceCatalog;
using FurpaMerkezApi.Application.Modules.MobileSync.WarehouseCatalog;
using FurpaMerkezApi.Application.Modules.OperasyonIslemleri.BelgeAkisTakibi;
using FurpaMerkezApi.Application.Modules.OperasyonIslemleri.DepoOperasyonPaneli;
using FurpaMerkezApi.Application.Modules.OperasyonIslemleri.FirmaEvrakTakibi;
using FurpaMerkezApi.Application.Modules.OperasyonIslemleri.UrunDagilimlari;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.BanknotTakipleri.Create;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.BanknotTakipleri.Detail;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.BanknotTakipleri.List;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.BirlikKartSorgulama;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaCirolari.Detail;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaCirolari.List;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaCirolari.Overview;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.YeniKasaAnalizleri;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaSayimlari.Commands;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaSayimlari.Files;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaSayimlari.Lookups;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaSayimlari.Queries;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaHareketAktarimi;
using FurpaMerkezApi.Application.Modules.MuhasebeIslemleri.MuhasebeIzlemeMerkezi;
using FurpaMerkezApi.Infrastructure.Modules.MuhasebeIslemleri.MuhasebeIzlemeMerkezi;
using FurpaMerkezApi.Infrastructure.Modules.OperasyonIslemleri.BelgeAkisTakibi;
using FurpaMerkezApi.Infrastructure.Modules.OperasyonIslemleri.Common;
using FurpaMerkezApi.Infrastructure.Modules.OperasyonIslemleri.DepoOperasyonPaneli;
using FurpaMerkezApi.Infrastructure.Modules.OperasyonIslemleri.FirmaEvrakTakibi;
using FurpaMerkezApi.Infrastructure.Modules.OperasyonIslemleri.UrunDagilimlari;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.Hks;
using FurpaMerkezApi.Infrastructure.Modules.Common;
using FurpaMerkezApi.Infrastructure.Modules.Common.PurchasePricing;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaCiroAktarimi;
using FurpaMerkezApi.Application.Modules.SevkIslemleri.Common;
using FurpaMerkezApi.Application.Modules.SevkIslemleri.DepolarArasiSevkler.Detail;
using FurpaMerkezApi.Application.Modules.SevkIslemleri.DepolarArasiSevkler.Create;
using FurpaMerkezApi.Application.Modules.SevkIslemleri.DepolarArasiSevkler.List;
using FurpaMerkezApi.Application.Modules.SevkIslemleri.FirmaSevkleri.Create;
using FurpaMerkezApi.Application.Modules.SevkIslemleri.FirmaSevkleri.Detail;
using FurpaMerkezApi.Application.Modules.SevkIslemleri.FirmaSevkleri.List;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.AlinanFirmaSiparisleri.Detail;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.AlinanFirmaSiparisleri.List;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.AlinanDepoSiparisleri.BakeryReport;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.AlinanDepoSiparisleri.Detail;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.AlinanDepoSiparisleri.List;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.AlinanDepoSiparisleri.Print;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.VerilenFirmaSiparisleri.Create;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.VerilenFirmaSiparisleri.Detail;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.VerilenFirmaSiparisleri.List;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.VerilenFirmaSiparisleri.SupplierProducts;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.VerilenDepoSiparisleri.Create;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.VerilenDepoSiparisleri.Detail;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.VerilenDepoSiparisleri.List;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.EtiketBelgeleri.Create;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.EtiketBelgeleri.Detail;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.EtiketBelgeleri.List;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.EtiketBelgeleri.Products;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.EtiketBelgeleri.Tags;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.ManavMalKabulVeEtiket;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KunyeEtiketYazdirma;
using FurpaMerkezApi.Application.Modules.StokIslemleri.SayimSonuclari.Create;
using FurpaMerkezApi.Application.Modules.StokIslemleri.SayimSonuclari.Detail;
using FurpaMerkezApi.Application.Modules.StokIslemleri.SayimSonuclari.List;
using FurpaMerkezApi.Application.Modules.StokIslemleri.SayimSonuclari.Offline;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.AlinanDepoSiparisleri.Print;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.AlinanDepoSiparisleri.BakeryReport;
using FurpaMerkezApi.Application.Modules.StokIslemleri.StokAnomaliMerkezi;
using FurpaMerkezApi.Application.Modules.StokIslemleri.SktRafKontrolu;
using FurpaMerkezApi.Application.Modules.StokIslemleri.MasrafFisleri.Create;
using FurpaMerkezApi.Application.Modules.StokIslemleri.MasrafFisleri.Detail;
using FurpaMerkezApi.Application.Modules.StokIslemleri.MasrafFisleri.List;
using FurpaMerkezApi.Application.Modules.OperasyonIslemleri.Operations;
using FurpaMerkezApi.Application.Modules.OrtakIslemler.Duyurular;
using FurpaMerkezApi.Application.Modules.OrtakIslemler.SikayetOneri;
using FurpaMerkezApi.Application.Modules.RaporIslemleri.PromosyonRaporlari;
using FurpaMerkezApi.Application.Modules.RaporIslemleri.SatisAnalizleri;
using FurpaMerkezApi.Application.Modules.RaporIslemleri.StokRaporlari;
using FurpaMerkezApi.Application.Modules.RaporIslemleri.TedarikciPerformansKarnesi;
using FurpaMerkezApi.Application.Modules.StokIslemleri.Virmanlar.Create;
using FurpaMerkezApi.Application.Modules.StokIslemleri.Virmanlar.ConversionSuggestion;
using FurpaMerkezApi.Application.Modules.StokIslemleri.Virmanlar.Detail;
using FurpaMerkezApi.Application.Modules.StokIslemleri.Virmanlar.List;
using FurpaMerkezApi.Application.Modules.StokIslemleri.ZayiatFisleri.Create;
using FurpaMerkezApi.Application.Modules.StokIslemleri.ZayiatFisleri.Detail;
using FurpaMerkezApi.Application.Modules.StokIslemleri.ZayiatFisleri.List;
using FurpaMerkezApi.Infrastructure.Authentication;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.Ayarlar;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.Soforler;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.TerminalCihazlari;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.VeritabaniIzleme;
using FurpaMerkezApi.Infrastructure.Modules.AramaIslemleri.ProductCustomerSuggestions;
using FurpaMerkezApi.Infrastructure.Modules.AramaIslemleri.ProductLatestTag;
using FurpaMerkezApi.Infrastructure.Modules.AramaIslemleri.ProductAvailability;
using FurpaMerkezApi.Infrastructure.Modules.AramaIslemleri.ResolveBarcode;
using FurpaMerkezApi.Infrastructure.Modules.AramaIslemleri.SearchCustomers;
using FurpaMerkezApi.Infrastructure.Modules.DuzeltmeIslemleri.MikroEvrakDuzenleme;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.PosMuhasebeAktarimi;
using FurpaMerkezApi.Infrastructure.Modules.FaturaIslemleri.FaturaGonderimi;
using FurpaMerkezApi.Infrastructure.Modules.FaturaIslemleri.FaturaGoruntuleme;
using FurpaMerkezApi.Infrastructure.Modules.AramaIslemleri.SearchProducts;
using FurpaMerkezApi.Infrastructure.Modules.AramaIslemleri.SearchWarehouses;
using FurpaMerkezApi.Infrastructure.Modules.GreenGrocer.ProductCases;
using FurpaMerkezApi.Infrastructure.Modules.GreenGrocer.Operations;
using FurpaMerkezApi.Infrastructure.Modules.GreenGrocer.Reports;
using FurpaMerkezApi.Infrastructure.Modules.Home.DepoOncelikleri;
using FurpaMerkezApi.Infrastructure.Modules.Common.CompanyMovements;
using FurpaMerkezApi.Infrastructure.Modules.IadeIslemleri.DepoIadeleri.Create;
using FurpaMerkezApi.Infrastructure.Modules.IadeIslemleri.DepoIadeleri.Detail;
using FurpaMerkezApi.Infrastructure.Modules.IadeIslemleri.DepoIadeleri.EligibleProducts;
using FurpaMerkezApi.Infrastructure.Modules.IadeIslemleri.DepoIadeleri.List;
using FurpaMerkezApi.Infrastructure.Modules.IadeIslemleri.FirmaIadeleri.Create;
using FurpaMerkezApi.Infrastructure.Modules.IadeIslemleri.FirmaIadeleri.Detail;
using FurpaMerkezApi.Infrastructure.Modules.IadeIslemleri.FirmaIadeleri.List;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.BanknotTakipleri;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.BanknotTakipleri.Create;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.BanknotTakipleri.Detail;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.BanknotTakipleri.List;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KasaCirolari;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KasaCirolari.Detail;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KasaCirolari.List;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KasaCirolari.Overview;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.YeniKasaAnalizleri;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KasaSayimlari.Commands;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KasaSayimlari.Files;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KasaSayimlari.Lookups;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KasaSayimlari.Queries;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KasaHareketAktarimi;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KasaCiroAktarimi;
using FurpaMerkezApi.Infrastructure.Modules.MalKabulIslemleri.Common.EIrsaliyeLookup;
using FurpaMerkezApi.Infrastructure.Modules.MalKabulIslemleri.DepoMalKabulleri.Detail;
using FurpaMerkezApi.Infrastructure.Modules.MalKabulIslemleri.DepoMalKabulleri.List;
using FurpaMerkezApi.Infrastructure.Modules.MalKabulIslemleri.FirmaMalKabulleri.Detail;
using FurpaMerkezApi.Infrastructure.Modules.MalKabulIslemleri.FirmaMalKabulleri.List;
using FurpaMerkezApi.Infrastructure.Modules.MalKabulIslemleri.MalKabulFarklari;
using FurpaMerkezApi.Infrastructure.Modules.MalKabulIslemleri.MalKabuller.Accept;
using FurpaMerkezApi.Infrastructure.Modules.MalKabulIslemleri.MalKabuller.CompanyReceiving;
using FurpaMerkezApi.Infrastructure.Modules.MalKabulIslemleri.MalKabuller.CompanyReceiving.Offline;
using FurpaMerkezApi.Infrastructure.Modules.MobileSync.CustomerCatalog;
using FurpaMerkezApi.Infrastructure.Modules.MobileSync.ProductPriceCatalog;
using FurpaMerkezApi.Infrastructure.Modules.MobileSync.WarehouseCatalog;
using FurpaMerkezApi.Infrastructure.Modules.SevkIslemleri.Common;
using FurpaMerkezApi.Infrastructure.Modules.SevkIslemleri.DepolarArasiSevkler.Create;
using FurpaMerkezApi.Infrastructure.Modules.SevkIslemleri.DepolarArasiSevkler.Detail;
using FurpaMerkezApi.Infrastructure.Modules.SevkIslemleri.DepolarArasiSevkler.List;
using FurpaMerkezApi.Infrastructure.Modules.SevkIslemleri.FirmaSevkleri.Create;
using FurpaMerkezApi.Infrastructure.Modules.SevkIslemleri.FirmaSevkleri.Detail;
using FurpaMerkezApi.Infrastructure.Modules.SevkIslemleri.FirmaSevkleri.List;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.AlinanFirmaSiparisleri.Detail;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.AlinanFirmaSiparisleri.List;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.AlinanDepoSiparisleri.Detail;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.AlinanDepoSiparisleri.List;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.Common;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.VerilenFirmaSiparisleri.Create;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.VerilenFirmaSiparisleri.Detail;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.VerilenFirmaSiparisleri.List;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.VerilenFirmaSiparisleri.SupplierProducts;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.VerilenDepoSiparisleri.Create;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.VerilenDepoSiparisleri.Detail;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.VerilenDepoSiparisleri.List;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.EtiketBelgeleri;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.EtiketBelgeleri.Create;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.EtiketBelgeleri.Detail;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.EtiketBelgeleri.List;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.EtiketBelgeleri.Products;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.EtiketBelgeleri.Tags;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.ManavMalKabulVeEtiket;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KunyeEtiketYazdirma;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.SayimSonuclari.Create;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.SayimSonuclari.Detail;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.SayimSonuclari.List;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.SayimSonuclari.Offline;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.StokAnomaliMerkezi;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.SktRafKontrolu;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.Common;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.MasrafFisleri.Create;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.MasrafFisleri.Detail;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.MasrafFisleri.List;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.BirlikKartSorgulama;
using FurpaMerkezApi.Infrastructure.Modules.OperasyonIslemleri.Operations;
using FurpaMerkezApi.Infrastructure.Modules.OrtakIslemler.Duyurular;
using FurpaMerkezApi.Infrastructure.Modules.OrtakIslemler.SikayetOneri;
using FurpaMerkezApi.Infrastructure.Modules.RaporIslemleri.PromosyonRaporlari;
using FurpaMerkezApi.Infrastructure.Modules.RaporIslemleri.SatisAnalizleri;
using FurpaMerkezApi.Infrastructure.Modules.RaporIslemleri.StokRaporlari;
using FurpaMerkezApi.Infrastructure.Modules.RaporIslemleri.TedarikciPerformansKarnesi;
using FurpaMerkezApi.Application.Modules.RaporIslemleri.CiroHedefRaporlari;
using FurpaMerkezApi.Infrastructure.Modules.RaporIslemleri.CiroHedefRaporlari;
using FurpaMerkezApi.Application.Modules.RaporIslemleri.MalKabulRaporlari;
using FurpaMerkezApi.Infrastructure.Modules.RaporIslemleri.MalKabulRaporlari;
using FurpaMerkezApi.Application.Modules.RaporIslemleri.KasaRaporlari;
using FurpaMerkezApi.Infrastructure.Modules.RaporIslemleri.KasaRaporlari;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.VerilenFirmaSiparisleri.Approval;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.VerilenFirmaSiparisleri.Approval;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.Virmanlar;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.Virmanlar.ConversionSuggestion;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.Virmanlar.Create;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.Virmanlar.Detail;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.Virmanlar.List;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.ZayiatFisleri.Create;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.ZayiatFisleri.Detail;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.ZayiatFisleri.List;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Persistence.Axata;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa;
using FurpaMerkezApi.Infrastructure.Persistence.FurpaB2B;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Puan;
using FurpaMerkezApi.Infrastructure.Persistence.Shopigo;
using FurpaMerkezApi.Infrastructure.Services;
using FurpaMerkezApi.Infrastructure.Services.MikroApi;
using FurpaMerkezApi.Infrastructure.OfflineSync;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.OnerilenDepoSiparisleri.List;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.OnerilenDepoSiparisleri.SourceProducts;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.OnerilenFirmaSiparisleri.List;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.OnerilenDepoSiparisleri.List;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.OnerilenDepoSiparisleri.SourceProducts;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.OnerilenFirmaSiparisleri.List;

namespace FurpaMerkezApi.Infrastructure.DependencyInjection;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var authConnection = configuration.GetConnectionString("AuthConnection");
        var (mikroConnectionName, mikroWriteConnectionName) = ResolveMikroConnectionNames(configuration);
        var mikroConnection = configuration.GetConnectionString(mikroConnectionName);
        var mikroWriteConnection = configuration.GetConnectionString(mikroWriteConnectionName);
        var furpaConnection = configuration.GetConnectionString("FurpaConnection");
        var furpaB2BConnection = configuration.GetConnectionString("FurpaB2BConnection");
        var axataConnection = configuration.GetConnectionString("AxataConnection");
        var puanConnection = configuration.GetConnectionString("PuanConnection");
        var shopigoCiroConnection = configuration.GetConnectionString("ShopigoCiroConnection");
        var defaultCommandTimeoutSeconds = GetDatabaseCommandTimeoutSeconds(
            configuration,
            "DefaultSeconds",
            300);
        var authCommandTimeoutSeconds = GetDatabaseCommandTimeoutSeconds(
            configuration,
            "AuthSeconds",
            defaultCommandTimeoutSeconds);
        var mikroReadCommandTimeoutSeconds = GetDatabaseCommandTimeoutSeconds(
            configuration,
            "MikroReadSeconds",
            defaultCommandTimeoutSeconds);
        var mikroWriteCommandTimeoutSeconds = GetDatabaseCommandTimeoutSeconds(
            configuration,
            "MikroWriteSeconds",
            defaultCommandTimeoutSeconds);
        var furpaCommandTimeoutSeconds = GetDatabaseCommandTimeoutSeconds(
            configuration,
            "FurpaSeconds",
            defaultCommandTimeoutSeconds);
        var axataCommandTimeoutSeconds = GetDatabaseCommandTimeoutSeconds(
            configuration,
            "AxataSeconds",
            defaultCommandTimeoutSeconds);
        var puanCommandTimeoutSeconds = GetDatabaseCommandTimeoutSeconds(
            configuration,
            "PuanSeconds",
            defaultCommandTimeoutSeconds);
        var shopigoCiroCommandTimeoutSeconds = GetDatabaseCommandTimeoutSeconds(
            configuration,
            "ShopigoCiroSeconds",
            defaultCommandTimeoutSeconds);

        if (string.IsNullOrWhiteSpace(authConnection))
        {
            throw new InvalidOperationException("Connection string 'AuthConnection' was not found.");
        }

        if (string.IsNullOrWhiteSpace(mikroConnection))
        {
            throw new InvalidOperationException($"Connection string '{mikroConnectionName}' was not found.");
        }

        if (string.IsNullOrWhiteSpace(mikroWriteConnection))
        {
            throw new InvalidOperationException($"Connection string '{mikroWriteConnectionName}' was not found.");
        }

        if (string.IsNullOrWhiteSpace(furpaConnection))
        {
            throw new InvalidOperationException("Connection string 'FurpaConnection' was not found.");
        }

        if (string.IsNullOrWhiteSpace(furpaB2BConnection))
        {
            furpaB2BConnection = BuildSqlServerConnectionStringForDatabase(furpaConnection, "FurpaB2B");
        }

        var jwtSection = configuration.GetSection("Jwt");

        var jwtOptions = new JwtOptions
        {
            Issuer = jwtSection["Issuer"] ?? string.Empty,
            Audience = jwtSection["Audience"] ?? string.Empty,
            SecretKey = jwtSection["SecretKey"] ?? string.Empty,
            ExpiryMinutes = int.TryParse(jwtSection["ExpiryMinutes"], out var expiryMinutes) ? expiryMinutes : 120,
            RefreshTokenExpiryDays = int.TryParse(jwtSection["RefreshTokenExpiryDays"], out var refreshTokenExpiryDays)
                ? refreshTokenExpiryDays
                : 14
        };

        services.AddHttpClient();
        services.AddHttpClient(nameof(UyumsoftConnectedQueryService), client =>
        {
            client.Timeout = TimeSpan.FromMinutes(5);
        });
        services.Configure<MikroApiOptions>(configuration.GetSection(MikroApiOptions.SectionName));
        ConfigureRuntimeSection<MikroApiWriteAuditOptions>(services, configuration, MikroApiWriteAuditOptions.SectionName);
        ConfigureRuntimeSection<MikroWriteRoutingOptions>(services, configuration, MikroWriteRoutingOptions.SectionName);
        ConfigureRuntimeSection<MikroWriteBatchingOptions>(services, configuration, MikroWriteBatchingOptions.SectionName);
        ConfigureRuntimeSection<CompanyReceivingRulesOptions>(
            services,
            configuration,
            CompanyReceivingRulesOptions.SectionName);
        ConfigureRuntimeSection<DocumentFlowTrackingOptions>(services, configuration, DocumentFlowTrackingOptions.SectionName);
        ConfigureRuntimeSection<SuggestedWarehouseOrderOptions>(
            services,
            configuration,
            SuggestedWarehouseOrderOptions.SectionName);
        ConfigureRuntimeSection<SuggestedCompanyOrderOptions>(
            services,
            configuration,
            SuggestedCompanyOrderOptions.SectionName);
        services.Configure<WarehouseReturnProductOptions>(
            configuration.GetSection(WarehouseReturnProductOptions.SectionName));
        ConfigureRuntimeSection<InvoiceViewingAutomaticSynchronizationOptions>(
            services,
            configuration,
            InvoiceViewingAutomaticSynchronizationOptions.SectionName);
        services.Configure<ProductDistributionMailOptions>(
            configuration.GetSection(ProductDistributionMailOptions.SectionName));
        ConfigureRuntimeSection<GreenGrocerProductCaseOptions>(
            services,
            configuration,
            GreenGrocerProductCaseOptions.SectionName);
        ConfigureRuntimeSection<DatabaseMonitoringOptions>(
            services,
            configuration,
            DatabaseMonitoringOptions.SectionName);
        services.Configure<TerminalInstallationOptions>(
            configuration.GetSection(TerminalInstallationOptions.SectionName));
        services.AddSingleton<MikroApiAuthBlockFactory>();
        services.AddSingleton<MikroApiWriteAuditService>();
        services.AddSingleton<MikroApiWriteAuditReconciliationCursor>();
        services.AddScoped<MikroApiWriteAuditReconciliationService>();
        services.AddHostedService<MikroApiWriteAuditReconciliationWorker>();
        services.AddHttpClient<MikroApiClient>((serviceProvider, client) =>
        {
            var mikroApiOptions = serviceProvider.GetRequiredService<IOptionsMonitor<MikroApiOptions>>().CurrentValue;

            if (Uri.TryCreate(mikroApiOptions.BaseUrl, UriKind.Absolute, out var baseUri) &&
                (baseUri.Scheme == Uri.UriSchemeHttp || baseUri.Scheme == Uri.UriSchemeHttps))
            {
                client.BaseAddress = baseUri;
            }

            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(mikroApiOptions.TimeoutSeconds, 1, 600));
        });
        services.Configure<AxataSynchronizationOptions>(configuration.GetSection("AxataSynchronization"));
        services.Configure<TrendyolGoOptions>(configuration.GetSection(TrendyolGoOptions.SectionName));
        // Pin the mode to the hosted services selected at startup, including during settings reloads.
        var executionMode = TrendyolGoOperationalOptions.Read(configuration).ExecutionMode;
        if (executionMode is not (TrendyolGoOptions.Direct or TrendyolGoOptions.DurableQueue))
            throw new InvalidOperationException("Geçersiz TrendyolGo:ExecutionMode.");
        services.PostConfigure<TrendyolGoOptions>(value =>
        {
            TrendyolGoOperationalOptions.ApplyOverride(configuration, value);
            value.ExecutionMode = executionMode;
        });
        ConfigureRuntimeSection<EDespatchRuntimeOptions>(services, configuration, EDespatchRuntimeOptions.SectionName);
        services.AddHttpClient<TrendyolGoApiClient>((serviceProvider, client) =>
        {
            var trendyolGoOptions = serviceProvider
                .GetRequiredService<IOptionsMonitor<TrendyolGoOptions>>()
                .CurrentValue;

            if (Uri.TryCreate(trendyolGoOptions.BaseUrl, UriKind.Absolute, out var baseUri) &&
                baseUri.Scheme == Uri.UriSchemeHttps)
            {
                client.BaseAddress = baseUri;
            }

            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(trendyolGoOptions.TimeoutSeconds, 1, 300));
        });
        services.AddSingleton(Options.Create(jwtOptions));
        services.AddSingleton(Options.Create(new MikroWriteOptions(
            mikroWriteConnection,
            mikroWriteConnectionName,
            configuration["MikroWrite:StockReceiptExpenseCode"] ?? "0032")));
        var eDespatchEndpointUrl = UyumsoftHttps.Normalize(configuration["EDespatch:EndpointUrl"]);
        services.AddSingleton(Options.Create(new EDespatchOptions(
            eDespatchEndpointUrl,
            configuration["EDespatch:Username"] ?? string.Empty,
            configuration["EDespatch:Password"] ?? string.Empty,
            configuration["EDespatch:SupplierCustomerCode"] ?? string.Empty,
            configuration["EDespatch:ProfileId"] ?? string.Empty,
            configuration["EDespatch:DespatchAdviceTypeCode"] ?? string.Empty,
            configuration["EDespatch:CountryCode"] ?? string.Empty,
            configuration["EDespatch:CountryName"] ?? string.Empty,
            configuration.GetValue("EDespatch:TimeoutSeconds", 60))));
        var eDespatchUsername = configuration["EDespatch:Username"] ?? string.Empty;
        var eDespatchPassword = configuration["EDespatch:Password"] ?? string.Empty;
        var eDespatchWsdlUrl = UyumsoftHttps.Normalize(configuration["EDespatch:WsdlUrl"]);
        var eInvoiceUsername = configuration["EInvoice:Username"];
        var eInvoicePassword = configuration["EInvoice:Password"];

        services.AddSingleton(Options.Create(new UyumsoftConnectedServicesOptions(
            new UyumsoftServiceEndpointOptions(
                UyumsoftHttps.Normalize(configuration["EInvoice:EndpointUrl"]),
                UyumsoftHttps.Normalize(configuration["EInvoice:WsdlUrl"]),
                string.IsNullOrWhiteSpace(eInvoiceUsername) ? eDespatchUsername : eInvoiceUsername,
                string.IsNullOrWhiteSpace(eInvoicePassword) ? eDespatchPassword : eInvoicePassword,
                configuration["EInvoice:ContractName"] is { Length: > 0 } einvoiceContract and not "IBasicIntegration"
                    ? einvoiceContract : "IIntegration",
                configuration.GetValue<int?>("EInvoice:TimeoutSeconds")),
            new UyumsoftServiceEndpointOptions(
                eDespatchEndpointUrl,
                eDespatchWsdlUrl,
                eDespatchUsername,
                eDespatchPassword,
                configuration["EDespatch:ContractName"] is { Length: > 0 } edespatchContract and not "IBasicDespatchIntegration"
                    ? edespatchContract : "IDespatchIntegration",
                configuration.GetValue<int?>("EDespatch:TimeoutSeconds")))));
        services.AddSingleton(Options.Create(new OperationsExportOptions(
            configuration["OperationsExport:BasePath"] ?? string.Empty)));

        services.AddDbContext<AuthDbContext>(options =>
        {
            if (IsSqlServerConnectionString(authConnection))
            {
                options.UseSqlServer(
                    authConnection,
                    sqlServer =>
                    {
                        sqlServer.EnableRetryOnFailure(
                            maxRetryCount: 3,
                            maxRetryDelay: TimeSpan.FromSeconds(5),
                            errorNumbersToAdd: null);
                        sqlServer.CommandTimeout(authCommandTimeoutSeconds);
                    });

                return;
            }

            options.UseNpgsql(
                authConnection,
                npgsql =>
                {
                    npgsql.MigrationsAssembly(typeof(AuthDbContext).Assembly.FullName);
                    npgsql.CommandTimeout(authCommandTimeoutSeconds);
                });
        });

        services.AddSingleton(provider => new MikroWaitDiagnostics(
            mikroConnection, mikroWriteConnection,
            provider.GetRequiredService<IOptionsMonitor<DatabaseMonitoringOptions>>(),
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<MikroWaitDiagnostics>>()));

        services.AddDbContext<MikroDbContext>(options =>
            options.UseSqlServer(
                mikroConnection,
                sqlServer =>
                {
                    sqlServer.EnableRetryOnFailure();
                    sqlServer.CommandTimeout(mikroReadCommandTimeoutSeconds);
                }));

        services.AddDbContext<MikroWriteDbContext>(options =>
            options.AddInterceptors(new MikroStockMovementLockMonitor()).UseSqlServer(
                mikroWriteConnection,
                sqlServer =>
                {
                    sqlServer.EnableRetryOnFailure(
                        maxRetryCount: 3,
                        maxRetryDelay: TimeSpan.FromSeconds(5),
                        errorNumbersToAdd: [1205, 4891]);
                    sqlServer.CommandTimeout(mikroWriteCommandTimeoutSeconds);
                }));

        services.AddDbContext<FurpaDbContext>(options =>
            options.UseSqlServer(
                furpaConnection,
                sqlServer =>
                {
                    sqlServer.EnableRetryOnFailure();
                    sqlServer.CommandTimeout(furpaCommandTimeoutSeconds);
                }));

        services.AddDbContext<FurpaB2BDbContext>(options =>
            options.UseSqlServer(
                furpaB2BConnection,
                sqlServer =>
                {
                    sqlServer.EnableRetryOnFailure();
                    sqlServer.CommandTimeout(furpaCommandTimeoutSeconds);
                }));

        if (!string.IsNullOrWhiteSpace(axataConnection))
        {
            services.AddDbContext<AxataDbContext>(options =>
                options.UseSqlServer(
                    axataConnection,
                    sqlServer =>
                    {
                        // AXATA SQL does not support EF's OPENJSON-based collection translation.
                        // Compatibility level 120 makes collection Contains generate classic IN clauses.
                        sqlServer.UseCompatibilityLevel(120);
                        sqlServer.EnableRetryOnFailure(
                            maxRetryCount: 3,
                            maxRetryDelay: TimeSpan.FromSeconds(5),
                            errorNumbersToAdd: null);
                        sqlServer.CommandTimeout(axataCommandTimeoutSeconds);
                    }));
        }

        if (!string.IsNullOrWhiteSpace(puanConnection))
        {
            services.AddDbContext<PuanDbContext>(options =>
                options.UseSqlServer(
                    puanConnection,
                    sqlServer =>
                    {
                        sqlServer.EnableRetryOnFailure();
                        sqlServer.CommandTimeout(puanCommandTimeoutSeconds);
                    }));

            services.AddScoped<IBirlikKartSorgulamaUseCase, BirlikKartSorgulamaExecutor>();
        }
        else
        {
            services.AddScoped<IBirlikKartSorgulamaUseCase, PuanConnectionNotConfiguredBirlikKartSorgulamaExecutor>();
        }

        if (!string.IsNullOrWhiteSpace(shopigoCiroConnection))
        {
            services.AddDbContext<ShopigoCiroDbContext>(options =>
                options.UseSqlServer(
                    shopigoCiroConnection,
                    sqlServer =>
                {
                    sqlServer.EnableRetryOnFailure();
                    sqlServer.CommandTimeout(shopigoCiroCommandTimeoutSeconds);
                }));
        }

        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<WorkerRuntimeMonitor>();
        services.AddSingleton<IWorkerMonitoringService>(serviceProvider =>
            serviceProvider.GetRequiredService<WorkerRuntimeMonitor>());
        services.AddScoped<IPasswordHasher, PasswordHasher>();
        services.AddScoped<IJwtTokenFactory, JwtTokenFactory>();
        services.AddScoped<ISessionAccessProfileResolver, SessionAccessProfileResolver>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddHostedService<EDespatchMetadataUpdateWorker>();
        services.AddScoped<EDespatchService>();
        services.AddScoped<IEDespatchService>(serviceProvider =>
            serviceProvider.GetRequiredService<EDespatchService>());
        services.AddScoped<IEDespatchMetadataUpdateProcessor>(serviceProvider =>
            serviceProvider.GetRequiredService<EDespatchService>());
        services.AddScoped<IEInvoiceDocumentRenderer, EInvoiceDocumentRenderer>();
        services.AddScoped<UblTrInvoiceBusinessRuleValidator>();
        services.AddSingleton<UblTrInvoiceXmlValidator>();
        services.AddScoped<IUyumsoftConnectedQueryService, UyumsoftConnectedQueryService>();
        services.AddScoped<IUserManagementService, UserManagementService>();
        services.AddScoped<IRoleService, RoleService>();
        services.AddScoped<IPermissionService, PermissionService>();
        services.AddScoped<ISikayetOneriService, SikayetOneriService>();
        services.AddScoped<IDuyurularService, DuyurularService>();
        services.AddScoped<IHomeWarehousePrioritiesService, HomeWarehousePrioritiesService>();
        services.AddScoped<IHksService, HksService>();
        services.AddScoped<IAyarlarService, AyarlarService>();
        services.AddScoped<IDespatchDriverService, DespatchDriverService>();
        services.AddScoped<DatabaseMonitoringService>();
        services.AddScoped<IDatabaseMonitoringService>(serviceProvider =>
            serviceProvider.GetRequiredService<DatabaseMonitoringService>());
        services.AddScoped<SafeWriteReconciliationService>();
        services.AddHostedService<SafeWriteReconciliationWorker>();
        services.AddScoped<ISafeWriteReviewService, SafeWriteReviewService>();
        services.AddScoped<ISafeWriteRecoveryDispatcher, SafeWriteRecoveryDispatcher>();
        services.AddSingleton<TerminalVersionManifestProvider>();
        services.AddScoped<ITerminalInstallationService, TerminalInstallationService>();
        services.AddScoped<IMikroDocumentEditingService, MikroDocumentEditingService>();
        services.AddScoped<MobileOfflineSyncService>();
        services.AddScoped<ISearchProductsUseCase, SearchProductsUseCase>();
        services.AddScoped<IGetProductAvailabilityUseCase, GetProductAvailabilityUseCase>();
        services.AddScoped<ISearchCustomersUseCase, SearchCustomersUseCase>();
        services.AddScoped<ISearchWarehousesUseCase, SearchWarehousesUseCase>();
        services.AddScoped<ISearchSourceWarehousesUseCase, SearchSourceWarehousesUseCase>();
        services.AddScoped<IResolveBarcodeUseCase, ResolveBarcodeUseCase>();
        services.AddScoped<IGetProductCustomerSuggestionsUseCase, GetProductCustomerSuggestionsUseCase>();
        services.AddScoped<IGetProductLatestTagUseCase, GetProductLatestTagUseCase>();
        services.AddScoped<IGetMobileProductPriceCatalogUseCase, GetMobileProductPriceCatalogUseCase>();
        services.AddScoped<IGetMobileCustomerCatalogUseCase, GetMobileCustomerCatalogUseCase>();
        services.AddScoped<IGetMobileWarehouseCatalogUseCase, GetMobileWarehouseCatalogUseCase>();
        services.AddScoped<IGreenGrocerLabelStatsReader, SqlGreenGrocerLabelStatsReader>();
        services.AddScoped<IGreenGrocerProductCaseService, GreenGrocerProductCaseService>();
        services.AddScoped<IGreenGrocerOperationsUseCase, GreenGrocerOperationsUseCase>();
        services.AddScoped<IGreenGrocerReportsUseCase, GreenGrocerReportsUseCase>();
        services.AddScoped<IDeleteGreenGrocerOrderUseCase, DeleteGreenGrocerOrderUseCase>();
        services.AddScoped<CompanyOrderDetailQueryExecutor>();
        services.AddScoped<CompanyOrderListQueryExecutor>();
        services.AddScoped<WarehouseOrderListQueryExecutor>();
        services.AddScoped<WarehouseOrderDetailQueryExecutor>();
        services.AddScoped<ReceivedWarehouseOrderBulkPrintQueryExecutor>();
        services.AddScoped<IListSuggestedWarehouseOrdersUseCase, ListSuggestedWarehouseOrdersUseCase>();
        services.AddScoped<IListSuggestedCompanyOrdersUseCase, ListSuggestedCompanyOrdersUseCase>();
        services.AddScoped<CompanyMovementDetailQueryExecutor>();
        services.AddScoped<CompanyMovementListQueryExecutor>();
        services.AddScoped<CompanyMovementWriteService>();
        services.AddScoped<InvoiceSendingService>();
        services.AddSingleton<InvoiceViewingSynchronizationProgressStore>();
        services.AddSingleton<InvoiceViewingSynchronizationJobQueue>();
        services.AddScoped<InvoiceViewingService>();
        services.AddScoped<UyumsoftInboxInvoiceSyncService>();
        services.AddScoped<InvoiceViewingQueryExecutor>();
        services.AddScoped<InventoryCountDetailQueryExecutor>();
        services.AddScoped<InventoryCountListQueryExecutor>();
        services.AddScoped<InventoryCountWriteService>();
        services.AddScoped<StockReceiptDetailQueryExecutor>();
        services.AddScoped<StockReceiptListQueryExecutor>();
        services.AddScoped<StockReceiptWriteService>();
        services.AddScoped<VirmanDetailQueryExecutor>();
        services.AddScoped<VirmanListQueryExecutor>();
        services.AddScoped<VirmanWriteService>();
        services.AddScoped<Application.Modules.StokIslemleri.EtParcalama.IMeatBreakdownService, Modules.StokIslemleri.EtParcalama.MeatBreakdownService>();
        services.AddScoped<LabelDocumentQueryExecutor>();
        services.AddScoped<LabelDocumentWriteService>();
        services.AddSingleton<ILabelPromotionLookup, ShopigoLabelPromotionLookup>();
        services.AddScoped<LabelProductQueryExecutor>();
        services.AddScoped<LabelTagQueryExecutor>();
        services.AddScoped<IManavMalKabulVeEtiketService, ManavMalKabulVeEtiketService>();
        services.AddScoped<BanknoteTrackQueryExecutor>();
        services.AddScoped<BanknoteTrackWriteService>();
        services.AddScoped<WarehouseShippingDetailQueryExecutor>();
        services.AddScoped<WarehouseShippingListQueryExecutor>();
        services.AddScoped<IUpdateWarehouseShippingDocumentUseCase, UpdateWarehouseShippingDocumentUseCase>();
        services.AddScoped<IListReceivedCompanyOrdersUseCase, ListReceivedCompanyOrdersUseCase>();
        services.AddScoped<IGetReceivedCompanyOrderDetailUseCase, GetReceivedCompanyOrderDetailUseCase>();
        services.AddScoped<IListReceivedWarehouseOrdersUseCase, ListReceivedWarehouseOrdersUseCase>();
        services.AddScoped<IGetReceivedWarehouseOrderDetailUseCase, GetReceivedWarehouseOrderDetailUseCase>();
        services.AddScoped<IGetReceivedWarehouseOrdersForPrintUseCase, GetReceivedWarehouseOrdersForPrintUseCase>();
        services.AddScoped<IGetBakeryProductionReportUseCase, GetBakeryProductionReportUseCase>();
        services.AddScoped<IListIssuedCompanyOrdersUseCase, ListIssuedCompanyOrdersUseCase>();
        services.AddScoped<IGetIssuedCompanyOrderDetailUseCase, GetIssuedCompanyOrderDetailUseCase>();
        services.AddScoped<PurchaseFinancialSnapshotResolver>();
        services.AddScoped<ICreateIssuedCompanyOrderUseCase, CreateIssuedCompanyOrderUseCase>();
        services.AddScoped<IListIssuedCompanyOrderSupplierProductsUseCase, ListIssuedCompanyOrderSupplierProductsUseCase>();
        services.AddScoped<IListIssuedWarehouseOrdersUseCase, ListIssuedWarehouseOrdersUseCase>();
        services.AddScoped<IGetIssuedWarehouseOrderDetailUseCase, GetIssuedWarehouseOrderDetailUseCase>();
        services.AddScoped<ICreateIssuedWarehouseOrderUseCase, CreateIssuedWarehouseOrderUseCase>();
        services.AddScoped<IGetInterWarehouseShipmentDetailUseCase, GetInterWarehouseShipmentDetailUseCase>();
        services.AddScoped<IListInterWarehouseShipmentsUseCase, ListInterWarehouseShipmentsUseCase>();
        services.AddScoped<ICreateInterWarehouseShipmentUseCase, CreateInterWarehouseShipmentUseCase>();
        services.AddScoped<ICreateCompanyShipmentUseCase, CreateCompanyShipmentUseCase>();
        services.AddScoped<IGetCompanyShipmentDetailUseCase, GetCompanyShipmentDetailUseCase>();
        services.AddScoped<IListCompanyShipmentsUseCase, ListCompanyShipmentsUseCase>();
        services.AddScoped<ICreateWarehouseReturnUseCase, CreateWarehouseReturnUseCase>();
        services.AddScoped<IGetWarehouseReturnDetailUseCase, GetWarehouseReturnDetailUseCase>();
        services.AddScoped<IListWarehouseReturnsUseCase, ListWarehouseReturnsUseCase>();
        services.AddScoped<IListWarehouseReturnEligibleProductsUseCase, ListWarehouseReturnEligibleProductsUseCase>();
        services.AddScoped<ICreateCompanyReturnUseCase, CreateCompanyReturnUseCase>();
        services.AddScoped<IGetCompanyReturnDetailUseCase, GetCompanyReturnDetailUseCase>();
        services.AddScoped<IListCompanyReturnsUseCase, ListCompanyReturnsUseCase>();
        services.AddScoped<IListPendingWarehouseReceivingsUseCase, ListPendingWarehouseReceivingsUseCase>();
        services.AddScoped<IGetPendingWarehouseReceivingDetailUseCase, GetPendingWarehouseReceivingDetailUseCase>();
        services.AddScoped<IListCompanyReceivingDocumentsUseCase, ListCompanyReceivingDocumentsUseCase>();
        services.AddScoped<IGetCompanyReceivingDocumentDetailUseCase, GetCompanyReceivingDocumentDetailUseCase>();
        services.AddScoped<IGetInboundDespatchLookupUseCase, GetInboundDespatchLookupUseCase>();
        services.AddScoped<IAcceptWarehouseReceivingUseCase, AcceptWarehouseReceivingUseCase>();
        services.AddScoped<WarehouseReceivingDifferenceReturnService>();
        services.AddScoped<IRetryWarehouseReceivingDifferenceReturnUseCase, RetryWarehouseReceivingDifferenceReturnUseCase>();
        services.AddScoped<IListWarehouseReceivingDifferencesUseCase, ListWarehouseReceivingDifferencesUseCase>();
        services.AddScoped<CompanyReceivingSimilarityCheck>();
        services.AddScoped<CreateCompanyReceivingUseCase>();
        services.AddScoped<ICreateCompanyReceivingUseCase>(serviceProvider =>
            serviceProvider.GetRequiredService<CreateCompanyReceivingUseCase>());
        services.AddScoped<IGetCompanyReceivingOfflineSyncStatusUseCase, GetCompanyReceivingOfflineSyncStatusUseCase>();
        services.AddScoped<IListInvoiceSendingDocumentsUseCase, ListInvoiceSendingDocumentsUseCase>();
        services.AddScoped<IGetInvoiceSendingDocumentUseCase, GetInvoiceSendingDocumentUseCase>();
        services.AddScoped<IGetInvoiceSendingPdfUseCase, GetInvoiceSendingPdfUseCase>();
        services.AddScoped<IRenderInvoiceSendingDocumentUseCase, RenderInvoiceSendingDocumentUseCase>();
        services.AddScoped<IValidateInvoiceSendingDocumentsUseCase, ValidateInvoiceSendingDocumentsUseCase>();
        services.AddScoped<ISendInvoiceSendingDocumentsUseCase, SendInvoiceSendingDocumentsUseCase>();
        services.AddScoped<IRetryInvoiceSendingDocumentsUseCase, RetryInvoiceSendingDocumentsUseCase>();
        services.AddScoped<IListInvoiceReturnReferenceCandidatesUseCase, ListInvoiceReturnReferenceCandidatesUseCase>();
        services.AddScoped<IUpdateInvoiceReturnReferenceUseCase, UpdateInvoiceReturnReferenceUseCase>();
        services.AddScoped<IListInvoiceViewingDocumentsUseCase, ListInvoiceViewingDocumentsUseCase>();
        services.AddScoped<ISynchronizeInvoiceViewingDocumentsUseCase, SynchronizeInvoiceViewingDocumentsUseCase>();
        services.AddScoped<IGetInvoiceViewingSynchronizationProgressUseCase, GetInvoiceViewingSynchronizationProgressUseCase>();
        services.AddScoped<IRenderInvoiceViewingDocumentUseCase, RenderInvoiceViewingDocumentUseCase>();
        services.AddScoped<IGetInvoiceViewingDocumentUseCase, GetInvoiceViewingDocumentUseCase>();
        services.AddScoped<ISetInvoiceViewingPrintedStateUseCase, SetInvoiceViewingPrintedStateUseCase>();
        services.AddScoped<IListOutageReceiptsUseCase, ListOutageReceiptsUseCase>();
        services.AddScoped<IGetOutageReceiptDetailUseCase, GetOutageReceiptDetailUseCase>();
        services.AddScoped<ICreateOutageReceiptUseCase, CreateOutageReceiptUseCase>();
        services.AddScoped<IListExpenseReceiptsUseCase, ListExpenseReceiptsUseCase>();
        services.AddScoped<IGetExpenseReceiptDetailUseCase, GetExpenseReceiptDetailUseCase>();
        services.AddScoped<ICreateExpenseReceiptUseCase, CreateExpenseReceiptUseCase>();
        services.AddScoped<IListInventoryCountsUseCase, ListInventoryCountsUseCase>();
        services.AddScoped<IGetInventoryCountDetailUseCase, GetInventoryCountDetailUseCase>();
        services.AddScoped<ICreateInventoryCountUseCase, CreateInventoryCountUseCase>();
        services.AddScoped<IGetInventoryCountOfflineSyncStatusUseCase, GetInventoryCountOfflineSyncStatusUseCase>();
        services.AddScoped<IStockAnomalyCenterService, StockAnomalyCenterService>();
        services.AddScoped<IExpiryShelfControlService, ExpiryShelfControlService>();
        services.AddScoped<ISalesAnalysisReportsUseCase, SalesAnalysisReportsUseCase>();
        services.AddScoped<IStockReportsUseCase, StockReportsUseCase>();
        services.AddScoped<IPromotionReportsUseCase, PromotionReportsUseCase>();
        services.AddScoped<ITedarikciPerformansKarnesiUseCase, TedarikciPerformansKarnesiUseCase>();
        services.AddScoped<ICiroHedefRaporlariUseCase, CiroHedefRaporlariUseCase>();
        services.AddScoped<IMalKabulRaporlariUseCase, MalKabulRaporlariUseCase>();
        services.AddScoped<IKasaRaporlariUseCase, KasaRaporlariUseCase>();
        services.AddScoped<PendingApprovalCompanyOrdersUseCases>();
        services.AddScoped<IListPendingApprovalCompanyOrdersUseCase>(sp => sp.GetRequiredService<PendingApprovalCompanyOrdersUseCases>());
        services.AddScoped<IApproveIssuedCompanyOrdersUseCase>(sp => sp.GetRequiredService<PendingApprovalCompanyOrdersUseCases>());
        services.AddScoped<CashTurnoverQueryExecutor>();
        services.AddScoped<IListCashTurnoversUseCase, ListCashTurnoversUseCase>();
        services.AddScoped<IGetCashTurnoverDetailUseCase, GetCashTurnoverDetailUseCase>();
        services.AddScoped<IGetCashTurnoverOverviewUseCase, GetCashTurnoverOverviewUseCase>();
        services.AddScoped<IYeniKasaAnalizleriService, YeniKasaAnalizleriService>();
        services.AddScoped<ICashSummaryQueriesUseCase, CashSummaryQueriesUseCase>();
        services.AddScoped<ICashSummaryLookupsUseCase, CashSummaryLookupsUseCase>();
        services.AddScoped<ICashSummaryCommandsUseCase, CashSummaryCommandsUseCase>();
        services.AddScoped<IGetCashSummaryZReportTotalUseCase, GetCashSummaryZReportTotalUseCase>();
        services.AddScoped<IKasaHareketAktarimiService, KasaHareketAktarimiService>();
        services.AddScoped<IMuhasebeIzlemeMerkeziService, MuhasebeIzlemeMerkeziService>();
        services.AddScoped<IKasaCiroAktarimiService, KasaCiroAktarimiService>();
        services.AddScoped<IListBanknoteTracksUseCase, ListBanknoteTracksUseCase>();
        services.AddScoped<IGetBanknoteTrackDailySummaryTotalUseCase, GetBanknoteTrackDailySummaryTotalUseCase>();
        services.AddScoped<IGetBanknoteTrackDetailUseCase, GetBanknoteTrackDetailUseCase>();
        services.AddScoped<ICreateBanknoteTrackUseCase, CreateBanknoteTrackUseCase>();
        services.AddScoped<IListLabelDocumentsUseCase, ListLabelDocumentsUseCase>();
        services.AddScoped<IGetLabelDocumentProductsUseCase, GetLabelDocumentProductsUseCase>();
        services.AddScoped<IGetLabelProductUseCase, GetLabelProductUseCase>();
        services.AddScoped<ICreateLabelDocumentUseCase, CreateLabelDocumentUseCase>();
        services.AddScoped<IListLabelPriceChangedProductsUseCase, ListLabelPriceChangedProductsUseCase>();
        services.AddScoped<IListLabelActivePromotionProductsUseCase, ListLabelActivePromotionProductsUseCase>();
        services.AddScoped<IListLabelRecentProductsUseCase, ListLabelRecentProductsUseCase>();
        services.AddScoped<IListLabelTagsUseCase, ListLabelTagsUseCase>();
        services.AddScoped<IListKunyeLabelTagsUseCase, ListKunyeLabelTagsUseCase>();
        services.AddScoped<IListManavCodeListUseCase, ListManavCodeListUseCase>();
        services.AddScoped<IListVirmansUseCase, ListVirmansUseCase>();
        services.AddScoped<IGetVirmanDetailUseCase, GetVirmanDetailUseCase>();
        services.AddScoped<IVirmanConversionSuggestionUseCase, VirmanConversionSuggestionUseCase>();
        services.AddScoped<ICreateVirmanUseCase, CreateVirmanUseCase>();
        services.AddSingleton<AxataSynchronizationQueue>();
        services.AddScoped<AxataSynchronizationExecutionCoordinator>();
        services.AddScoped<AxataSynchronizationManualDocumentService>();
        services.AddScoped<AxataSynchronizationOutboxWriter>();
        services.AddScoped<AxataSynchronizationDocumentStateService>();
        services.AddScoped<AxataSynchronizationLiveTransportService>();
        services.AddScoped<AxataOrderSentFlagService>();
        services.AddScoped<IAxataProductSynchronizationService, AxataProductSynchronizationService>();
        services.AddScoped<AxataOutboundDeliveryImportService>();
        services.AddScoped<AxataOrderDocumentFlowRecorder>();
        services.AddScoped<AxataImportDocumentFlowRecorder>();
        services.AddScoped<IAxataOutboundDeliveryImportService>(serviceProvider =>
            serviceProvider.GetRequiredService<AxataOutboundDeliveryImportService>());
        services.AddScoped<IAxataG01InboundAtfImportService, AxataG01InboundAtfImportService>();
        services.AddScoped<IAxataDynamicCensusImportService, AxataDynamicCensusImportService>();
        services.AddScoped<IAxataIntegrationAuditService>(serviceProvider =>
            serviceProvider.GetRequiredService<AxataOutboundDeliveryImportService>());
        services.AddScoped<AxataSynchronizationConnectionProbeService>();
        services.AddScoped<IAxataWarehouseOperationsService, AxataWarehouseOperationsService>();
        services.AddScoped<IAxataSynchronizationService, AxataSynchronizationService>();
        services.AddScoped<IPosMuhasebeAktarimiService, PosMuhasebeAktarimiService>();
        services.AddScoped<ITrendyolGoIntegrationService, TrendyolGoIntegrationService>();
        services.AddScoped<TrendyolGoStorageMode>();
        services.AddScoped<TrendyolGoRuntimeSettingsProvider>();
        services.AddScoped<ITrendyolGoBulkDispatchStores, TrendyolGoBulkDispatchStores>();
        services.AddScoped<ITrendyolGoBranchConnectionCheck, TrendyolGoBranchConnectionCheck>();
        services.AddSingleton<ITrendyolGoBranchProbe, TrendyolGoBranchProbe>();
        services.AddScoped<ITrendyolGoAdministrationService, TrendyolGoAdministrationService>();
        services.AddScoped<TrendyolGoBranchPosPriceSyncService>();
        services.AddScoped<TrendyolGoBatchFollowUpQueue>();
        services.AddScoped<TrendyolGoProductBarcodeMappingService>();
        services.AddScoped<ITrendyolGoBatchWorkflowQueries>(serviceProvider =>
            serviceProvider.GetRequiredService<TrendyolGoBatchFollowUpQueue>());
        services.AddScoped<ITrendyolGoIssueReview, TrendyolGoIssueReview>();
        services.AddScoped<TrendyolGoProductChecks>();
        services.AddScoped<TrendyolGoBatchFollowUpProcessor>();
        services.AddScoped<TrendyolGoQueueMaintenance>();
        services.AddSingleton(new TrendyolGoPriceStockSnapshotCoordinator(executionMode == TrendyolGoOptions.Direct));
        services.AddScoped<TrendyolGoPriceStockWorkbench>();
        services.AddScoped<ITrendyolGoPriceStockWorkbench>(serviceProvider =>
            serviceProvider.GetRequiredService<TrendyolGoPriceStockWorkbench>());
        services.AddScoped<ITrendyolGoCatalogWorkbench, TrendyolGoCatalogWorkbench>();
        services.AddScoped<ITrendyolGoPriceStockSnapshotRefresher>(serviceProvider =>
            serviceProvider.GetRequiredService<TrendyolGoPriceStockWorkbench>());
        if (executionMode == TrendyolGoOptions.Direct)
        {
            services.AddScoped<ITrendyolGoDirectPosWriter>(sp => sp.GetRequiredService<TrendyolGoBranchPosPriceSyncService>());
            services.AddScoped<TrendyolGoDirectDelivery>();
            services.AddScoped<Func<ITrendyolGoPriceStockSnapshotRefresher>>(sp =>
                () => sp.GetRequiredService<ITrendyolGoPriceStockSnapshotRefresher>());
        }
        else
        {
            services.AddHostedService<TrendyolGoQueueMaintenanceWorker>();
            services.AddHostedService<TrendyolGoPriceStockSnapshotWorker>();
            services.AddHostedService<TrendyolGoBatchFollowUpWorker>();
            services.AddHostedService<TrendyolGoBranchPosPriceSyncWorker>();
        }
        services.AddScoped<IAxataSynchronizationTaskHandler, FirmMasterSyncTaskHandler>();
        services.AddScoped<IAxataSynchronizationTaskHandler, ProductMasterSyncTaskHandler>();
        services.AddScoped<IAxataSynchronizationTaskHandler, IssuedWarehouseOrderSyncTaskHandler>();
        services.AddScoped<IAxataSynchronizationTaskHandler, ReceivedCompanyOrderSyncTaskHandler>();
        services.AddScoped<IAxataSynchronizationTaskHandler, WarehouseInboundOrderSyncTaskHandler>();
        services.AddScoped<IAxataSynchronizationTaskHandler, CompanyReceivingSyncTaskHandler>();
        services.AddScoped<IAxataSynchronizationTaskHandler, InventoryCountSyncTaskHandler>();
        services.AddScoped<IAxataSynchronizationTaskHandler, C01OutboundDeliveryImportTaskHandler>();
        services.AddScoped<IAxataSynchronizationTaskHandler, C02OutboundDeliveryImportTaskHandler>();
        services.AddScoped<IAxataSynchronizationTaskHandler, C03OutboundDeliveryImportTaskHandler>();
        services.AddScoped<IAxataSynchronizationTaskHandler, C04OutboundDeliveryImportTaskHandler>();
        services.AddScoped<IAxataSynchronizationTaskHandler, G01InboundAtfImportTaskHandler>();
        services.AddScoped<IAxataSynchronizationTaskHandler, G02InboundDeliveryImportTaskHandler>();
        services.AddHostedService<AxataSynchronizationWorker>();
        services.AddHostedService<AxataSynchronizationScheduler>();
        services.AddSingleton<OperationsJobQueue>();
        services.AddHostedService<OperationsJobWorker>();
        services.AddHostedService<InvoiceViewingSynchronizationWorker>();
        services.AddHostedService<InvoiceViewingAutomaticSynchronizationScheduler>();
        services.AddHostedService<DatabaseMonitoringWorker>();
        services.AddScoped<IOperationsService, OperationsService>();
        services.AddScoped<IWarehouseMovementMikroSnapshotReader, WarehouseMovementMikroSnapshotReader>();
        services.AddScoped<IAxataOrderMikroSnapshotReader, AxataOrderMikroSnapshotReader>();
        services.AddScoped<IDocumentFlowService, DocumentFlowService>();
        services.AddScoped<IWarehouseOperationsDashboardService, WarehouseOperationsDashboardService>();
        services.AddScoped<ICompanyDocumentTrackingService, CompanyDocumentTrackingService>();
        services.AddSingleton<IProductDistributionNotificationMailer, ProductDistributionNotificationMailer>();
        services.AddScoped<IProductDistributionService, ProductDistributionService>();
        services.AddScoped<OperationsFileGenerationService>();
        services.AddScoped<ISuggestedWarehouseSourceProductsUseCase, SuggestedWarehouseSourceProductsUseCase>();
        services.AddScoped<IYeniKasaYonetimiService, YeniKasaYonetimiService>();
        services.AddScoped<IShopigoPromotionService, ShopigoPromotionService>();

        return services;
    }

    private static (string ReadConnectionName, string WriteConnectionName) ResolveMikroConnectionNames(
        IConfiguration configuration)
    {
        var profile = configuration["MikroDatabase:Profile"];

        if (string.IsNullOrWhiteSpace(profile) || profile.Equals("Split", StringComparison.OrdinalIgnoreCase))
        {
            var writeConnectionName = string.IsNullOrWhiteSpace(configuration.GetConnectionString("MikroWriteConnection"))
                ? "testMikroConnection"
                : "MikroWriteConnection";

            return ("MikroConnection", writeConnectionName);
        }

        if (profile.Equals("Test", StringComparison.OrdinalIgnoreCase))
        {
            return ("testMikroConnection", "testMikroConnection");
        }

        if (profile.Equals("Live", StringComparison.OrdinalIgnoreCase))
        {
            return ("MikroConnection", "MikroConnection");
        }

        throw new InvalidOperationException(
            "Configuration value 'MikroDatabase:Profile' must be one of: Split, Test, Live.");
    }

    private static bool IsSqlServerConnectionString(string connectionString) =>
        connectionString.Contains("Server=", StringComparison.OrdinalIgnoreCase) ||
        connectionString.Contains("Data Source=", StringComparison.OrdinalIgnoreCase);

    private static string BuildSqlServerConnectionStringForDatabase(
        string sourceConnectionString,
        string databaseName)
    {
        var builder = new SqlConnectionStringBuilder(sourceConnectionString)
        {
            InitialCatalog = databaseName
        };

        return builder.ConnectionString;
    }

    private static int GetDatabaseCommandTimeoutSeconds(
        IConfiguration configuration,
        string key,
        int fallbackSeconds)
    {
        var defaultSeconds = configuration.GetValue<int?>("DatabaseCommandTimeouts:DefaultSeconds");
        var configuredSeconds = configuration.GetValue<int?>($"DatabaseCommandTimeouts:{key}");
        var seconds = configuredSeconds ?? defaultSeconds ?? fallbackSeconds;

        return Math.Clamp(seconds, 30, 1_800);
    }

    private static void ConfigureRuntimeSection<TOptions>(
        IServiceCollection services,
        IConfiguration configuration,
        string sectionName)
        where TOptions : class
    {
        services.AddOptions();
        services.AddSingleton<IOptionsChangeTokenSource<TOptions>>(
            new ConfigurationChangeTokenSource<TOptions>(Options.DefaultName, configuration.GetSection(sectionName)));
        services.AddSingleton<IConfigureOptions<TOptions>>(
            new Modules.AyarIslemleri.ApiAyarlari.ApiRuntimeSectionConfigureOptions<TOptions>(configuration, sectionName));
    }
}
