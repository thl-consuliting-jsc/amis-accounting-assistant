import psycopg2
from psycopg2.extras import RealDictCursor
import time
import subprocess
import os
import json

def get_connection(cfg):
    """Tạo kết nối tới PostgreSQL trên Máy A"""
    return psycopg2.connect(
        host=cfg.get("host", "127.0.0.1"),
        port=int(cfg.get("port", 54331)),
        dbname=cfg.get("database", "postgres"),
        user=cfg.get("username", "postgres"),
        password=cfg.get("password", "y2NrzEWOvsGnhNxa"),
        connect_timeout=5
    )

def test_connection(cfg):
    """Kiểm tra kết nối và đo độ trễ tới Máy A"""
    start_time = time.time()
    try:
        conn = get_connection(cfg)
        latency = round((time.time() - start_time) * 1000, 2)
        cur = conn.cursor(cursor_factory=RealDictCursor)
        
        cur.execute("SELECT version();")
        ver_row = cur.fetchone()
        version_str = ver_row["version"] if ver_row else "PostgreSQL"
        
        # Lấy danh sách databases
        cur.execute("SELECT datname FROM pg_database WHERE datistemplate = false ORDER BY datname;")
        dbs = [r["datname"] for r in cur.fetchall()]
        
        # Đếm tổng số bảng trong schema public
        cur.execute("SELECT count(*) as total FROM pg_tables WHERE schemaname = 'public';")
        tables_cnt = cur.fetchone()["total"]
        
        conn.close()
        return {
            "success": True,
            "latency_ms": latency,
            "version": version_str,
            "databases": dbs,
            "tables_count": tables_cnt,
            "message": f"Kết nối thành công tới Máy A ({cfg.get('host')}:{cfg.get('port')}) trong {latency}ms."
        }
    except Exception as e:
        latency = round((time.time() - start_time) * 1000, 2)
        return {
            "success": False,
            "latency_ms": latency,
            "message": f"Lỗi kết nối Máy A: {str(e)}"
        }

def get_overview_stats(cfg):
    """Lấy tổng hợp thống kê dữ liệu từ CSDL Máy A"""
    stats = {
        "connected": False,
        "total_invoices": 0,
        "purchase_invoices": 0,
        "sold_invoices": 0,
        "total_tax_filings": 0,
        "total_partners": 0,
        "total_products": 0,
        "total_employees": 0,
        "total_cash_records": 0,
        "total_bank_records": 0,
        "recent_invoices": []
    }
    
    try:
        conn = get_connection(cfg)
        cur = conn.cursor(cursor_factory=RealDictCursor)
        stats["connected"] = True
        
        def safe_count(sql):
            try:
                cur.execute(sql)
                r = cur.fetchone()
                return r["cnt"] if r and "cnt" in r else 0
            except:
                conn.rollback()
                return 0

        # Thống kê Hóa đơn
        stats["total_invoices"] = safe_count('SELECT count(*) as cnt FROM "Invoice";')
        stats["purchase_invoices"] = safe_count("SELECT count(*) as cnt FROM \"Invoice\" WHERE \"invoiceType\" = 'PURCHASE';")
        stats["sold_invoices"] = safe_count("SELECT count(*) as cnt FROM \"Invoice\" WHERE \"invoiceType\" = 'SOLD';")
        
        # Tờ khai
        stats["total_tax_filings"] = safe_count('SELECT count(*) as cnt FROM "ToKhaiMain";')
        
        # Danh mục
        stats["total_partners"] = safe_count('SELECT count(*) as cnt FROM "Partner";')
        stats["total_products"] = safe_count('SELECT count(*) as cnt FROM "Product";')
        stats["total_employees"] = safe_count('SELECT count(*) as cnt FROM "Employee";')
        
        # Tiền & Ngân hàng
        stats["total_cash_records"] = safe_count('SELECT count(*) as cnt FROM "CashBook";')
        stats["total_bank_records"] = safe_count('SELECT count(*) as cnt FROM "BankAccountTransaction";')
        
        # Lấy 5 hóa đơn mới nhất
        try:
            cur.execute('''
                SELECT "id", "invoiceType", "khhdon", "shdon", "tdlap", "nbanMst", "nbanTen", "nmuaMst", "nmuaTen", "tgttthue"
                FROM "Invoice"
                ORDER BY "tdlap" DESC NULLS LAST, "id" DESC
                LIMIT 5;
            ''')
            rows = cur.fetchall()
            for r in rows:
                if r.get("tdlap"):
                    r["tdlap"] = str(r["tdlap"])
                if r.get("tgttthue"):
                    r["tgttthue"] = float(r["tgttthue"])
            stats["recent_invoices"] = rows
        except:
            conn.rollback()

        conn.close()
    except Exception as e:
        stats["error"] = str(e)
        
    return stats

def get_invoices(cfg, invoice_type=None, tax_code=None, date_from=None, date_to=None, search=None, limit=50, offset=0):
    """Truy vấn danh sách hóa đơn từ Máy A"""
    results = {"total": 0, "items": []}
    try:
        conn = get_connection(cfg)
        cur = conn.cursor(cursor_factory=RealDictCursor)
        
        where_clauses = ["1=1"]
        params = []
        
        if invoice_type and invoice_type.upper() in ["PURCHASE", "SOLD"]:
            where_clauses.append('"invoiceType" = %s')
            params.append(invoice_type.upper())
            
        if tax_code:
            where_clauses.append('("nbanMst" ILIKE %s OR "nmuaMst" ILIKE %s)')
            params.extend([f"%{tax_code}%", f"%{tax_code}%"])
            
        if date_from:
            where_clauses.append('"tdlap" >= %s')
            params.append(date_from)
            
        if date_to:
            where_clauses.append('"tdlap" <= %s')
            params.append(date_to + " 23:59:59")
            
        if search:
            where_clauses.append('("shdon" ILIKE %s OR "khhdon" ILIKE %s OR "nbanTen" ILIKE %s OR "nmuaTen" ILIKE %s)')
            term = f"%{search}%"
            params.extend([term, term, term, term])
            
        where_sql = " AND ".join(where_clauses)
        
        # Đếm tổng
        count_sql = f'SELECT count(*) as total FROM "Invoice" WHERE {where_sql};'
        cur.execute(count_sql, params)
        results["total"] = cur.fetchone()["total"]
        
        # Lấy items
        query_sql = f'''
            SELECT "id", "invoiceType", "khmshdon", "khhdon", "shdon", "tdlap", 
                   "nbanMst", "nbanTen", "nbanDchi", "nmuaMst", "nmuaTen", "nmuaDchi",
                   "tgtcthue", "tgtthue", "tgttthue", "tthai"
            FROM "Invoice"
            WHERE {where_sql}
            ORDER BY "tdlap" DESC NULLS LAST, "shdon" DESC
            LIMIT %s OFFSET %s;
        '''
        cur.execute(query_sql, params + [limit, offset])
        rows = cur.fetchall()
        for r in rows:
            if r.get("tdlap"):
                r["tdlap"] = str(r["tdlap"])
            for col in ["tgtcthue", "tgtthue", "tgttthue"]:
                if r.get(col) is not None:
                    r[col] = float(r[col])
        results["items"] = rows
        conn.close()
    except Exception as e:
        results["error"] = str(e)
    return results

def get_invoice_detail(cfg, invoice_id):
    """Lấy chi tiết một hóa đơn và danh sách dòng hàng hóa (HdHhdVu)"""
    res = {"invoice": None, "items": []}
    try:
        conn = get_connection(cfg)
        cur = conn.cursor(cursor_factory=RealDictCursor)
        
        cur.execute('SELECT * FROM "Invoice" WHERE "id" = %s;', (invoice_id,))
        inv = cur.fetchone()
        if inv:
            for k, v in inv.items():
                if hasattr(v, 'isoformat'):
                    inv[k] = v.isoformat()
                elif isinstance(v, (int, float)) and k.startswith(('tg', 'st')):
                    inv[k] = float(v)
            res["invoice"] = inv
            
            # Lấy danh sách hàng hóa
            cur.execute('SELECT * FROM "HdHhdVu" WHERE "invoiceId" = %s ORDER BY "stt" ASC, "id" ASC;', (invoice_id,))
            items = cur.fetchall()
            for it in items:
                for k, v in it.items():
                    if isinstance(v, (int, float)):
                        it[k] = float(v)
            res["items"] = items
            
        conn.close()
    except Exception as e:
        res["error"] = str(e)
    return res

def get_tax_filings(cfg, limit=50, offset=0):
    """Lấy danh sách tờ khai thuế từ Máy A"""
    res = {"total": 0, "items": []}
    try:
        conn = get_connection(cfg)
        cur = conn.cursor(cursor_factory=RealDictCursor)
        
        cur.execute('SELECT count(*) as total FROM "ToKhaiMain";')
        res["total"] = cur.fetchone()["total"]
        
        cur.execute('''
            SELECT "id", "toKhaiId", "userName", "tenTTHC", "maGiaoDich", "toKhai", 
                   "kyTinhThue", "loaiToKhai", "ngayNop", "noiNop", "trangThai"
            FROM "ToKhaiMain"
            ORDER BY "ngayNop" DESC NULLS LAST, "id" DESC
            LIMIT %s OFFSET %s;
        ''', (limit, offset))
        items = cur.fetchall()
        for it in items:
            if it.get("ngayNop"):
                it["ngayNop"] = str(it["ngayNop"])
        res["items"] = items
        conn.close()
    except Exception as e:
        res["error"] = str(e)
    return res

def get_cash_and_bank(cfg, tab="cash", limit=50, offset=0):
    """Lấy dữ liệu Sổ quỹ tiền mặt hoặc Sổ phụ ngân hàng"""
    res = {"total": 0, "items": []}
    try:
        conn = get_connection(cfg)
        cur = conn.cursor(cursor_factory=RealDictCursor)
        
        if tab == "cash":
            cur.execute('SELECT count(*) as total FROM "CashBook";')
            res["total"] = cur.fetchone()["total"]
            cur.execute('''
                SELECT "id", "userTaxCode", "recordedDate", "documentDate", "documentNumber", 
                       "description", "receiptAmount", "paymentAmount", "partnerName"
                FROM "CashBook"
                ORDER BY "documentDate" DESC NULLS LAST, "documentNumber" DESC
                LIMIT %s OFFSET %s;
            ''', (limit, offset))
        else:
            cur.execute('SELECT count(*) as total FROM "BankAccountTransaction";')
            res["total"] = cur.fetchone()["total"]
            cur.execute('''
                SELECT "id", "userTaxCode", "bankAccountId", "recordedDate", "documentNumber", 
                       "documentDate", "description", "receiptAmount", "paymentAmount"
                FROM "BankAccountTransaction"
                ORDER BY "documentDate" DESC NULLS LAST, "documentNumber" DESC
                LIMIT %s OFFSET %s;
            ''', (limit, offset))
            
        items = cur.fetchall()
        for it in items:
            for k in ["recordedDate", "documentDate"]:
                if it.get(k):
                    it[k] = str(it[k])
            for k in ["receiptAmount", "paymentAmount"]:
                if it.get(k) is not None:
                    it[k] = float(it[k])
        res["items"] = items
        conn.close()
    except Exception as e:
        res["error"] = str(e)
    return res

def get_master_data(cfg, tab="partner", limit=50, offset=0):
    """Lấy danh mục đối tác hoặc hàng hóa"""
    res = {"total": 0, "items": []}
    try:
        conn = get_connection(cfg)
        cur = conn.cursor(cursor_factory=RealDictCursor)
        
        if tab == "partner":
            cur.execute('SELECT count(*) as total FROM "Partner";')
            res["total"] = cur.fetchone()["total"]
            cur.execute('''
                SELECT "id", "type", "name", "taxCode", "address", "legalRepresentative", "phoneNumber", "bankAccount"
                FROM "Partner"
                ORDER BY "name" ASC
                LIMIT %s OFFSET %s;
            ''', (limit, offset))
        else:
            cur.execute('SELECT count(*) as total FROM "Product";')
            res["total"] = cur.fetchone()["total"]
            cur.execute('''
                SELECT "id", "productCode", "name", "unit", "unitPrice", "soldUnitPrice"
                FROM "Product"
                ORDER BY "productCode" ASC
                LIMIT %s OFFSET %s;
            ''', (limit, offset))
            
        items = cur.fetchall()
        for it in items:
            for k in ["unitPrice", "soldUnitPrice"]:
                if it.get(k) is not None:
                    it[k] = float(it[k])
        res["items"] = items
        conn.close()
    except Exception as e:
        res["error"] = str(e)
    return res
