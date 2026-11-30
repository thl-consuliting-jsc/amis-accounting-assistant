from flask import Flask, render_template, request, jsonify, send_file
import json
import os
import io
import requests
import webbrowser
import threading

import database
import exporter

app = Flask(__name__)
CONFIG_PATH = os.path.join(os.path.dirname(__file__), "config.json")

def load_config():
    if os.path.exists(CONFIG_PATH):
        try:
            with open(CONFIG_PATH, "r", encoding="utf-8") as f:
                return json.load(f)
        except Exception as e:
            print("Error loading config:", e)
    return {
        "host": "127.0.0.1",
        "port": 54331,
        "database": "postgres",
        "username": "postgres",
        "password": "y2NrzEWOvsGnhNxa",
        "amisServerUrl": "http://103.107.183.86:9093",
        "webPort": 5050,
        "machineName": "May_A_Server"
    }

def save_config(cfg):
    with open(CONFIG_PATH, "w", encoding="utf-8") as f:
        json.dump(cfg, f, indent=2, ensure_ascii=False)

@app.route("/")
def index():
    return render_template("index.html")

@app.route("/api/config", methods=["GET", "POST"])
def api_config():
    if request.method == "POST":
        data = request.json or {}
        cfg = load_config()
        cfg.update(data)
        save_config(cfg)
        return jsonify({"success": True, "message": "Đã lưu cấu hình kết nối Máy A!"})
    return jsonify(load_config())

@app.route("/api/test-connection", methods=["POST"])
def api_test_connection():
    cfg = load_config()
    result = database.test_connection(cfg)
    return jsonify(result)

@app.route("/api/stats", methods=["GET"])
def api_stats():
    cfg = load_config()
    stats = database.get_overview_stats(cfg)
    return jsonify(stats)

@app.route("/api/invoices", methods=["GET"])
def api_invoices():
    cfg = load_config()
    inv_type = request.args.get("invoice_type")
    tax_code = request.args.get("tax_code")
    date_from = request.args.get("date_from")
    date_to = request.args.get("date_to")
    search = request.args.get("search")
    limit = int(request.args.get("limit", 50))
    offset = int(request.args.get("offset", 0))

    data = database.get_invoices(
        cfg,
        invoice_type=inv_type,
        tax_code=tax_code,
        date_from=date_from,
        date_to=date_to,
        search=search,
        limit=limit,
        offset=offset
    )
    return jsonify(data)

@app.route("/api/invoices/<invoice_id>", methods=["GET"])
def api_invoice_detail(invoice_id):
    cfg = load_config()
    data = database.get_invoice_detail(cfg, invoice_id)
    return jsonify(data)

@app.route("/api/export/invoices", methods=["GET"])
def api_export_invoices():
    cfg = load_config()
    inv_type = request.args.get("invoice_type")
    tax_code = request.args.get("tax_code")
    date_from = request.args.get("date_from")
    date_to = request.args.get("date_to")
    search = request.args.get("search")

    data = database.get_invoices(
        cfg,
        invoice_type=inv_type,
        tax_code=tax_code,
        date_from=date_from,
        date_to=date_to,
        search=search,
        limit=5000,
        offset=0
    )

    items = data.get("items", [])
    excel_stream = exporter.export_invoices_excel(items, cfg.get("machineName", "Máy A"))

    filename = f"Danh_Sach_Hoa_Don_{cfg.get('machineName', 'May_A')}.xlsx"
    return send_file(
        excel_stream,
        mimetype="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        as_attachment=True,
        download_name=filename
    )

@app.route("/api/tax-filings", methods=["GET"])
def api_tax_filings():
    cfg = load_config()
    limit = int(request.args.get("limit", 50))
    offset = int(request.args.get("offset", 0))
    data = database.get_tax_filings(cfg, limit=limit, offset=offset)
    return jsonify(data)

@app.route("/api/cash-bank", methods=["GET"])
def api_cash_bank():
    cfg = load_config()
    tab = request.args.get("tab", "cash")
    limit = int(request.args.get("limit", 50))
    offset = int(request.args.get("offset", 0))
    data = database.get_cash_and_bank(cfg, tab=tab, limit=limit, offset=offset)
    return jsonify(data)

@app.route("/api/master-data", methods=["GET"])
def api_master_data():
    cfg = load_config()
    tab = request.args.get("tab", "partner")
    limit = int(request.args.get("limit", 50))
    offset = int(request.args.get("offset", 0))
    data = database.get_master_data(cfg, tab=tab, limit=limit, offset=offset)
    return jsonify(data)

@app.route("/api/sync-to-amis", methods=["POST"])
def api_sync_to_amis():
    cfg = load_config()
    server_url = (cfg.get("amisServerUrl") or "http://103.107.183.86:9093").rstrip("/")
    
    # Kéo hóa đơn từ Máy A
    inv_data = database.get_invoices(cfg, limit=500)
    invoices = inv_data.get("items", [])
    
    if not invoices:
        return jsonify({
            "success": True, 
            "message": "Không có hóa đơn mới nào tại Máy A để đồng bộ."
        })

    # Đẩy lên AmisAssistant API
    target_api = f"{server_url}/api/accounting/sync/invoices"
    try:
        res = requests.post(
            target_api,
            json={
                "source": "FDI_POSTGRES_MAY_A",
                "machineName": cfg.get("machineName", "May_A"),
                "invoices": invoices
            },
            timeout=10
        )
        if res.status_code in [200, 201]:
            return jsonify({
                "success": True, 
                "message": f"Đã đồng bộ thành công {len(invoices)} hóa đơn sang VPS AmisAssistant!"
            })
        else:
            return jsonify({
                "success": False,
                "message": f"VPS phản hồi HTTP {res.status_code}: {res.text[:200]}"
            })
    except Exception as e:
        return jsonify({
            "success": False,
            "message": f"Lỗi gửi dữ liệu tới VPS ({target_api}): {str(e)}"
        })

def open_browser(port):
    time_to_wait = 1.2
    import time
    time.sleep(time_to_wait)
    webbrowser.open(f"http://localhost:{port}")

if __name__ == "__main__":
    cfg = load_config()
    port = int(cfg.get("webPort", 5050))
    print(f"============================================================")
    print(f"  FDI POSTGRES CONNECTOR - KẾT NỐI CSDL MÁY A")
    print(f"  Giao diện Web: http://localhost:{port}")
    print(f"  Máy A Target: {cfg.get('host')}:{cfg.get('port')}")
    print(f"============================================================")
    
    threading.Thread(target=open_browser, args=(port,), daemon=True).start()
    app.run(host="0.0.0.0", port=port, debug=False)
