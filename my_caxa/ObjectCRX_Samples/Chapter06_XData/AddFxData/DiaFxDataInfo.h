#pragma once
#include "Resource.h"
#include "afxwin.h"
#include <vector>
#include "DiaAddFxData.h"


typedef struct PTFX
{ 
	double x; 
	double y;
	double z;
}ptFX, PTFX1;

enum DATATYPE
{
	DATATYPE_STR = 0,
	DATATYPE_INT,
	DATATYPE_DOUBLE,
	DATATYPE_PT,
	DATATYPE_UNKOWN
};

struct FxData
{ 
	DATATYPE dataType;
	CString strValue;
	int nValue;
	double dValue;
	PTFX ptValue;
} ; 

class DiaFxDataInfo : public CDialogEx
{
	DECLARE_DYNAMIC(DiaFxDataInfo)

public:
	DiaFxDataInfo(CWnd* pParent = NULL);   // standard constructor
	virtual ~DiaFxDataInfo();

// Dialog Data
	enum { IDD = IDD_DIALOG_DATA };

protected:
	virtual void DoDataExchange(CDataExchange* pDX);    // DDX/DDV support
	virtual BOOL OnInitDialog();
	DECLARE_MESSAGE_MAP()
public:
	CListBox m_ctrDataList;
	afx_msg void OnBnClickedButton1();
public:
	std::vector<FxData> m_vecData;
	DATATYPE GetDataType(int i_nCount);
	afx_msg void OnBnClickedButton3();
	afx_msg void OnBnClickedButton2();
};
